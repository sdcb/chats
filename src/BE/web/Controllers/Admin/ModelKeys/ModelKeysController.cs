using Chats.BE.Controllers.Admin.Common;
using Chats.BE.Controllers.Admin.AdminModels.Dtos;
using Chats.BE.Controllers.Admin.ModelKeys.Dtos;
using Chats.BE.Controllers.Common.Dtos;
using Chats.BE.Infrastructure;
using Chats.BE.Services.Common;
using Chats.BE.Services.Models;
using Chats.BE.Services.Models.ChatServices;
using Chats.BE.Services.ProviderFiles;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Chats.DB;
using Chats.DB.Enums;

namespace Chats.BE.Controllers.Admin.ModelKeys;

[Route("api/admin/model-keys"), AuthorizeAdmin]
public class ModelKeysController(ChatsDB db) : ControllerBase
{
    [HttpGet]
    public async Task<ActionResult<ModelKeyDto[]>> GetAllModelKeys(CancellationToken cancellationToken)
    {
        ModelKeyDto[] result = await db.ModelKeys
            .OrderBy(x => x.Order).ThenByDescending(x => x.Id)
            .Select(x => new ModelKeyDto
            {
                Id = x.Id,
                ModelProviderId = x.CurrentSnapshot.ModelProviderId,
                Name = x.CurrentSnapshot.Name,
                Host = x.CurrentSnapshot.Host,
                Secret = x.CurrentSnapshot.Secret,
                CustomHeaders = x.CurrentSnapshot.CustomHeaders,
                CustomBody = x.CurrentSnapshot.CustomBody,
                SupportsFilesApi = x.CurrentSnapshot.SupportsFilesApi,
                CreatedAt = x.CreatedAt,
                EnabledModelCount = db.Models.Count(m => m.Enabled && m.CurrentSnapshot.ModelKeyId == x.Id),
                TotalModelCount = db.Models.Count(m => m.CurrentSnapshot.ModelKeyId == x.Id)
            })
            .ToArrayAsync(cancellationToken);

        for (int i = 0; i < result.Length; i++)
        {
            ModelKeyDto modelKey = result[i];
            result[i] = modelKey.WithMaskedKeys();
        }

        return Ok(result);
    }

    [HttpPut("{modelKeyId}")]
    public async Task<ActionResult> UpdateModelKey(short modelKeyId, [FromBody] UpdateModelKeyRequest request, CancellationToken cancellationToken)
    {
        if (!TryValidateModel(request))
        {
            return BadRequest(ModelState);
        }

        ModelKey? modelKey = await db.ModelKeys
            .Include(x => x.CurrentSnapshot)
            .FirstOrDefaultAsync(x => x.Id == modelKeyId, cancellationToken);
        if (modelKey == null)
        {
            return NotFound();
        }

        // 验证 ModelProviderId 是否有效
        if (!Enum.IsDefined(typeof(DBModelProvider), (int)request.ModelProviderId))
        {
            return BadRequest("Invalid model provider");
        }
        string? secret = modelKey.CurrentSnapshot.Secret;
        if (!secret.IsMaskedEquals(request.Secret))
        {
            secret = request.Secret;
        }

        if (modelKey.CurrentSnapshot.ModelProviderId != request.ModelProviderId
            || modelKey.CurrentSnapshot.Name != request.Name
            || modelKey.CurrentSnapshot.Host != request.Host
            || modelKey.CurrentSnapshot.Secret != secret
            || modelKey.CurrentSnapshot.CustomHeaders != request.CustomHeaders
            || modelKey.CurrentSnapshot.CustomBody != request.CustomBody
            || modelKey.CurrentSnapshot.SupportsFilesApi != request.SupportsFilesApi)
        {
            DateTime now = DateTime.UtcNow;
            modelKey.CurrentSnapshot = new ModelKeySnapshot
            {
                ModelKeyId = modelKey.Id,
                ModelProviderId = request.ModelProviderId,
                Name = request.Name,
                Host = request.Host,
                Secret = secret,
                CustomHeaders = request.CustomHeaders,
                CustomBody = request.CustomBody,
                SupportsFilesApi = request.SupportsFilesApi,
                CreatedAt = now,
            };
            modelKey.UpdatedAt = now;

            Model[] affectedModels = await db.Models
                .Include(x => x.CurrentSnapshot)
                .Where(x => x.CurrentSnapshot.ModelKeyId == modelKey.Id)
                .ToArrayAsync(cancellationToken);

            foreach (Model model in affectedModels)
            {
                model.CurrentSnapshot = CloneModelSnapshot(model, modelKey, now);
                model.UpdatedAt = now;
            }

            await db.SaveChangesAsync(cancellationToken);
        }

        return NoContent();
    }

    [HttpPost]
    public async Task<ActionResult> CreateModelKey([FromBody] UpdateModelKeyRequest request, CancellationToken cancellationToken)
    {
        if (!TryValidateModel(request))
        {
            return BadRequest(ModelState);
        }

        // 验证 ModelProviderId 是否有效
        if (!Enum.IsDefined(typeof(DBModelProvider), (int)request.ModelProviderId))
        {
            return BadRequest("Invalid model provider");
        }

        // 获取当前最大的 Order 值，以便将新的 ModelKey 放置在最后
        short maxOrder = await db.ModelKeys
            .OrderByDescending(x => x.Order)
            .Select(x => x.Order)
            .FirstOrDefaultAsync(cancellationToken);

        // 计算新的 Order 值
        int newOrder = maxOrder + ReorderHelper.Default.MoveStep;
        
        // 如果新的 Order 值超出了 short 的范围，需要重新排序所有 ModelKey
        if (newOrder > short.MaxValue)
        {
            ModelKey[] allModelKeys = await db.ModelKeys
                .OrderBy(x => x.Order).ThenByDescending(x => x.Id)
                .ToArrayAsync(cancellationToken);
            
            ReorderModelKeys(allModelKeys);
            await db.SaveChangesAsync(cancellationToken);
            
            // 重新获取最大值并计算新的 Order 值
            maxOrder = allModelKeys.Length > 0 ? allModelKeys[^1].Order : ReorderHelper.Default.ReorderStart;
            newOrder = maxOrder + ReorderHelper.Default.MoveStep;
            
            // 如果还是超出范围，使用最大可能值
            if (newOrder > short.MaxValue)
            {
                newOrder = short.MaxValue;
            }
        }

        DateTime now = DateTime.UtcNow;
        ModelKey newModelKey = new()
        {
            Order = (short)newOrder,
            CreatedAt = now,
            UpdatedAt = now,
            CurrentSnapshot = new ModelKeySnapshot
            {
                ModelProviderId = request.ModelProviderId,
                Name = request.Name,
                Host = request.Host,
                Secret = request.Secret,
                CustomHeaders = request.CustomHeaders,
                CustomBody = request.CustomBody,
                SupportsFilesApi = request.SupportsFilesApi,
                CreatedAt = now,
            },
        };
        db.ModelKeys.Add(newModelKey);
        await db.SaveChangesAsync(cancellationToken);

        newModelKey.CurrentSnapshot.ModelKeyId = newModelKey.Id;
        await db.SaveChangesAsync(cancellationToken);

        return Created(default(string), value: newModelKey.Id);
    }

    [HttpDelete("{modelKeyId}")]
    public async Task<ActionResult> DeleteModelKey(short modelKeyId, [FromServices] ProviderFileService providerFileService, CancellationToken cancellationToken)
    {
        if (await db.Models.AnyAsync(m => m.Enabled && m.CurrentSnapshot.ModelKeyId == modelKeyId, cancellationToken))
        {
            return BadRequest("Model key is in use");
        }

        ModelKey? modelKey = await db.ModelKeys
            .FirstOrDefaultAsync(x => x.Id == modelKeyId, cancellationToken);
        if (modelKey == null)
        {
            return NotFound();
        }

        Model[] disabledModels = await db.Models
            .Include(x => x.ApiKeys)
            .AsSplitQuery()
            .Where(x => !x.Enabled && x.CurrentSnapshot.ModelKeyId == modelKeyId)
            .ToArrayAsync(cancellationToken);

        if (disabledModels.Length > 0)
        {
            short[] disabledModelIds = disabledModels.Select(x => x.Id).ToArray();
            db.UserModels.RemoveRange(db.UserModels.Where(x => disabledModelIds.Contains(x.ModelId)));
            db.UserApiCaches.RemoveRange(db.UserApiCaches.Where(x => disabledModelIds.Contains(x.ModelId)));

            foreach (Model model in disabledModels)
            {
                model.ApiKeys.Clear();
            }

            db.Models.RemoveRange(disabledModels);
        }

        // Best-effort remote cleanup while the key's credentials still exist; mapping rows cascade with the key.
        await providerFileService.ReleaseForModelKeyAsync(modelKeyId, cancellationToken);

        db.ModelKeys.Remove(modelKey);
        await db.SaveChangesAsync(cancellationToken);

        return NoContent();
    }

    [HttpGet("{modelKeyId:int}/possible-models")]
    public async Task<ActionResult<PossibleModelDto[]>> ListModelKeyPossibleModels(short modelKeyId, [FromServices] ChatFactory cf, CancellationToken cancellationToken)
    {
        try
        {
            ModelKey? modelKey = await db
               .ModelKeys
               .Include(x => x.CurrentSnapshot)
               .AsSplitQuery()
               .FirstOrDefaultAsync(x => x.Id == modelKeyId, cancellationToken);

            if (modelKey == null)
            {
                return NotFound();
            }

            DBModelProvider modelProvider = (DBModelProvider)modelKey.CurrentSnapshot.ModelProviderId;

            DBApiType apiType = modelKey.CurrentSnapshot.Host switch
            {
                null => DBApiType.OpenAIChatCompletion,
                var x when x.Contains("anthropic", StringComparison.OrdinalIgnoreCase) => DBApiType.AnthropicMessages,
                var x when x.Contains("claude", StringComparison.OrdinalIgnoreCase) => DBApiType.AnthropicMessages,
                _ => DBApiType.OpenAIChatCompletion,
            };
            DateTime now = DateTime.UtcNow;
            Model dummyModel = new()
            {
                Enabled = true,
                CurrentSnapshot = new ModelSnapshot
                {
                    ModelId = 0,
                    ModelKeyId = modelKey.Id,
                    ModelKeySnapshotId = modelKey.CurrentSnapshotId,
                    ModelKeySnapshot = modelKey.CurrentSnapshot,
                    ApiTypeId = (byte)apiType,
                    Name = "dummy",
                    DeploymentName = "dummy",
                    CreatedAt = now,
                },
            };
            ChatService service = cf.CreateChatService(dummyModel);
            string[] models = await service.ListModels(modelKey.CurrentSnapshot, cancellationToken);
            
            // 先让 EF Core 只负责翻译数据库部分，再在内存中使用 Ordinal comparer 分组。
            // Queryable.GroupBy 的 comparer 参数不能被 EF Core 翻译为 SQL，会导致该端点在执行时抛出 InvalidOperationException。
            Model[] existingModels = await db.Models
                .Include(x => x.CurrentSnapshot)
                .ThenInclude(x => x.ModelKeySnapshot)
                .Where(x => x.CurrentSnapshot.ModelKeyId == modelKey.Id)
                .ToArrayAsync(cancellationToken);

            Dictionary<string, Model[]> existingModelsMap = existingModels
                .GroupBy(x => x.CurrentSnapshot.DeploymentName, StringComparer.Ordinal)
                .ToDictionary(x => x.Key, x => x.ToArray(), StringComparer.Ordinal);

            PossibleModelDto[] result = [.. models.Select(model => 
            {
                AdminModelDto? existingModelDto = null;
                if (existingModelsMap.TryGetValue(model, out Model[]? existingModels))
                {
                    Model existingModel = existingModels[0];

                    existingModelDto = new AdminModelDto
                    {
                        ModelId = existingModel.Id,
                        Name = existingModel.CurrentSnapshot.Name,
                        Enabled = existingModel.Enabled,
                        ModelKeyId = existingModel.CurrentSnapshot.ModelKeyId,
                        ModelProviderId = existingModel.CurrentSnapshot.ModelKeySnapshot.ModelProviderId,
                        InputFreshTokenPrice1M = existingModel.CurrentSnapshot.InputFreshTokenPrice1M,
                        OutputTokenPrice1M = existingModel.CurrentSnapshot.OutputTokenPrice1M,
                        InputCachedTokenPrice1M = existingModel.CurrentSnapshot.InputCachedTokenPrice1M,
                        DeploymentName = existingModel.CurrentSnapshot.DeploymentName,
                        AllowSearch = existingModel.CurrentSnapshot.AllowSearch,
                        AllowVision = existingModel.CurrentSnapshot.AllowVision,
                        AllowStreaming = existingModel.CurrentSnapshot.AllowStreaming,
                        AllowCodeExecution = existingModel.CurrentSnapshot.AllowCodeExecution,
                        SupportedEfforts = Model.GetSupportedEffortsAsArray(existingModel.CurrentSnapshot.SupportedEfforts),
                        SupportedFormats = Model.GetSupportedFormatsAsArray(existingModel.CurrentSnapshot.SupportedFormats),
                        OverrideUrl = existingModel.CurrentSnapshot.OverrideUrl,
                        CustomHeaders = existingModel.CurrentSnapshot.CustomHeaders,
                        CustomBody = existingModel.CurrentSnapshot.CustomBody,
                        MinTemperature = existingModel.CurrentSnapshot.MinTemperature,
                        MaxTemperature = existingModel.CurrentSnapshot.MaxTemperature,
                        ContextWindow = existingModel.CurrentSnapshot.ContextWindow,
                        MaxResponseTokens = existingModel.CurrentSnapshot.MaxResponseTokens,
                        AllowToolCall = existingModel.CurrentSnapshot.AllowToolCall,
                        SupportedImageSizes = Model.GetSupportedImageSizesAsArray(existingModel.CurrentSnapshot.SupportedImageSizes),
                        ApiType = (DBApiType)existingModel.CurrentSnapshot.ApiTypeId,
                        UseAsyncApi = existingModel.CurrentSnapshot.UseAsyncApi,
                        SupportsWebSockets = existingModel.CurrentSnapshot.SupportsWebSockets,
                        UseMaxCompletionTokens = existingModel.CurrentSnapshot.UseMaxCompletionTokens,
                        IsLegacy = existingModel.CurrentSnapshot.IsLegacy,
                        ThinkTagParserEnabled = existingModel.CurrentSnapshot.ThinkTagParserEnabled,
                        MaxThinkingBudget = existingModel.CurrentSnapshot.MaxThinkingBudget,
                        SupportsVisionLink = existingModel.CurrentSnapshot.SupportsVisionLink,
                    };
                }
                
                return new PossibleModelDto
                {
                    DeploymentName = model,
                    ExistingModel = existingModelDto,
                };
            })];

            return Ok(result);
        }
        catch (Exception ex)
        {
            return BadRequest(ex.ToString());
        }
    }

    [HttpPut("reorder")]
    public async Task<ActionResult> ReorderModelKeys([FromBody] ReorderRequest<short> request, CancellationToken cancellationToken)
    {
        // 验证被移动的 ModelKey 是否存在
        ModelKey? sourceModelKey = await db.ModelKeys
            .FirstOrDefaultAsync(x => x.Id == request.SourceId, cancellationToken);
        if (sourceModelKey == null)
        {
            return NotFound("Source model key not found");
        }

        // 验证 previous 和 next 的 ModelKey 是否存在（如果提供的话）
        ModelKey? previousModelKey = null;
        ModelKey? nextModelKey = null;

        if (request.PreviousId != null)
        {
            previousModelKey = await db.ModelKeys
                .FirstOrDefaultAsync(x => x.Id == request.PreviousId, cancellationToken);
            if (previousModelKey == null)
            {
                return NotFound("Previous model key not found");
            }
        }

        if (request.NextId != null)
        {
            nextModelKey = await db.ModelKeys
                .FirstOrDefaultAsync(x => x.Id == request.NextId, cancellationToken);
            if (nextModelKey == null)
            {
                return NotFound("Next model key not found");
            }
        }

        // 验证 previous 和 next 不能同时为空
        if (previousModelKey == null && nextModelKey == null)
        {
            return BadRequest("Both previous and next model keys cannot be null");
        }

        // 验证 previous 和 next 的顺序（Order 是从小到大排列的）
        if (previousModelKey != null && nextModelKey != null && previousModelKey.Order > nextModelKey.Order)
        {
            return BadRequest("Invalid order: previous model key should have smaller order than next model key");
        }

        // 尝试应用移动
        bool needReorder = !TryApplyMove(sourceModelKey, previousModelKey, nextModelKey);
        
        if (needReorder)
        {
            // 需要重新排序所有 ModelKey
            ModelKey[] allModelKeys = await db.ModelKeys
                .OrderBy(x => x.Order).ThenByDescending(x => x.Id)
                .ToArrayAsync(cancellationToken);
            
            ReorderModelKeys(allModelKeys);
            
            // 重新加载并应用移动
            sourceModelKey = allModelKeys.First(x => x.Id == request.SourceId);
            previousModelKey = request.PreviousId != null ? allModelKeys.First(x => x.Id == request.PreviousId) : null;
            nextModelKey = request.NextId != null ? allModelKeys.First(x => x.Id == request.NextId) : null;
            
            TryApplyMove(sourceModelKey, previousModelKey, nextModelKey);
        }

        if (db.ChangeTracker.HasChanges())
        {
            sourceModelKey.UpdatedAt = DateTime.UtcNow;
            await db.SaveChangesAsync(cancellationToken);
        }

        return NoContent();
    }

    private static bool TryApplyMove(ModelKey sourceModelKey, ModelKey? previousModelKey, ModelKey? nextModelKey)
    {
        return ReorderHelper.Default.TryApplyMove(sourceModelKey, previousModelKey, nextModelKey);
    }

    private static void ReorderModelKeys(ModelKey[] existingModelKeys)
    {
        ReorderHelper.Default.ReorderEntities(existingModelKeys);
    }

    private static ModelSnapshot CloneModelSnapshot(Model model, ModelKey modelKey, DateTime createdAt)
    {
        ModelSnapshot current = model.CurrentSnapshot;
        return new ModelSnapshot
        {
            ModelId = model.Id,
            Name = current.Name,
            DeploymentName = current.DeploymentName,
            ModelKeyId = modelKey.Id,
            ModelKeySnapshotId = modelKey.CurrentSnapshotId,
            ModelKeySnapshot = modelKey.CurrentSnapshot,
            ApiTypeId = current.ApiTypeId,
            InputFreshTokenPrice1M = current.InputFreshTokenPrice1M,
            InputCachedTokenPrice1M = current.InputCachedTokenPrice1M,
            OutputTokenPrice1M = current.OutputTokenPrice1M,
            AllowSearch = current.AllowSearch,
            AllowVision = current.AllowVision,
            AllowStreaming = current.AllowStreaming,
            AllowToolCall = current.AllowToolCall,
            AllowCodeExecution = current.AllowCodeExecution,
            ThinkTagParserEnabled = current.ThinkTagParserEnabled,
            MinTemperature = current.MinTemperature,
            MaxTemperature = current.MaxTemperature,
            ContextWindow = current.ContextWindow,
            MaxResponseTokens = current.MaxResponseTokens,
            SupportedEfforts = current.SupportedEfforts,
            SupportedFormats = current.SupportedFormats,
            OverrideUrl = current.OverrideUrl,
            CustomHeaders = current.CustomHeaders,
            CustomBody = current.CustomBody,
            SupportedImageSizes = current.SupportedImageSizes,
            UseAsyncApi = current.UseAsyncApi,
            SupportsWebSockets = current.SupportsWebSockets,
            UseMaxCompletionTokens = current.UseMaxCompletionTokens,
            IsLegacy = current.IsLegacy,
            MaxThinkingBudget = current.MaxThinkingBudget,
            SupportsVisionLink = current.SupportsVisionLink,
            CreatedAt = createdAt,
        };
    }
}
