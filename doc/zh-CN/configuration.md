# 配置说明（appsettings.json）

[English](../en-US/configuration.md) | **简体中文**

Chats 基于 .NET 配置系统读取配置，优先级从高到低为：

1. **命令行参数**（如 `--DBType=sqlite`、`--ConnectionStrings:ChatsDB=...`）
2. **环境变量**（如 `DBType`、`ConnectionStrings__ChatsDB`）
3. **appsettings.json**（默认配置文件）

> 提示：嵌套配置在环境变量中用双下划线 `__` 表示层级，例如 `ConnectionStrings__ChatsDB`、`CodeInterpreter__DefaultTimeoutSeconds`。

---

### 配置项汇总

| 配置名                                                                                                                           | 默认值                                  | 注意事项                    |
| -------------------------------------------------------------------------------------------------------------------------------- | --------------------------------------- | --------------------------- |
| [`--urls`](#11---urls)                                                                                                           | `http://localhost:5000`                 | 重要，控制后端监听地址      |
| [`Logging:LogLevel:Default`](#12-loggingleveldefault)                                                                            | `Information`                           | 控制默认日志级别            |
| [`Logging:LogLevel:Microsoft.EntityFrameworkCore.Database.Command`](#13-logginglevelmicrosoftentityframeworkcoredatabasecommand) | `Warning`                               | 控制SQL日志输出             |
| [`AllowedHosts`](#14-allowedhosts)                                                                                               | `*`                                     | 限制允许的Host头            |
| [`FE_URL`](#21-fe_url)                                                                                                           | `http://localhost:3001`                 | 必须配置，影响CORS策略      |
| URL 加密密钥（数据库自动管理）                                                                                                   | 首次启动自动生成                        | 加密 ID、签名文件链接（见 3.1） |
| [`DBType`](#41-dbtype)                                                                                                           | `sqlite`                                | 支持sqlite/mssql/postgresql |
| [`ConnectionStrings:ChatsDB`](#42-connectionstringschatsdb)                                                                      | `Data Source=./AppData/chats.db`        | 必须配置                    |
| [`CodePod:IsWindowsContainer`](#51-codepodiswindowscontainer)                                                                    | `false`                                 | 影响Docker端点和命令        |
| [`CodePod:DockerEndpoint`](#52-codepod​dockerendpoint)                                                                           | `null`                                  | null时自动选择默认端点      |
| [`CodePod:WorkDir`](#53-codepodworkdir)                                                                                          | `/app`                                  | 建议保持默认值              |
| [`CodePod:ArtifactsDir`](#54-codepodartifactsdir)                                                                                | `artifacts`                             | 相对于WorkDir的子目录       |
| [`CodePod:LabelPrefix`](#55-codepodlabelprefix)                                                                                  | `codepod`                               | 用于容器命名和标签          |
| [`CodePod:OutputOptions:MaxOutputBytes`](#56-codepodoutputoptionsmaxoutputbytes)                                                 | `8192`                                  | 8KB，超过会截断             |
| [`CodeInterpreter:DefaultImage`](#61-codeinterpreterdefaultimage)                                                                | `sdcb/code-interpreter:latest`            | 新建会话默认镜像            |
| [`CodeInterpreter:DefaultImageDescription`](#62-codeinterpreterdefaultimagedescription)                                          | `Pre-installed with common packages...` | 用于丰富系统提示词          |
| [`CodeInterpreter:DefaultTimeoutSeconds`](#63-codeinterpreterdefaulttimeoutseconds)                                              | `300`                                   | null表示近似无限(24小时)    |
| [`CodeInterpreter:SessionIdleTimeoutSeconds`](#64-codeinterpretersessionidletimeoutseconds)                                      | `1800`                                  | 30分钟，会话空闲超时        |
| [`CodeInterpreter:DefaultNetworkMode`](#65-codeinterpreterdefaultnetworkmode)                                                    | `bridge`                                | none/bridge/host            |
| [`CodeInterpreter:MaxAllowedNetworkMode`](#66-codeinterpretermaxallowednetworkmode)                                              | `bridge`                                | 限制最大网络权限            |
| [`CodeInterpreter:DefaultResourceLimits`](#67-codeinterpreterdefaultresourcelimits)                                              | 见详情                                  | 内存2GB/CPU 2核/进程200     |
| [`CodeInterpreter:MaxResourceLimits`](#68-codeinterpretermaxresourcelimits)                                                      | 全部`null`                              | null表示不限制              |
| [`CodeInterpreter:MaxArtifactsFilesToUpload`](#69-codeinterpretermaxartifactsfilestoupload)                                      | `50`                                    | 每轮最多交付/附加文件数     |
| [`CodeInterpreter:MaxSingleUploadBytes`](#610-codeinterpretermaxsingleuploadbytes)                                               | `157286400`                             | 150MB，单文件限制           |
| [`CodeInterpreter:MaxTotalUploadBytesPerTurn`](#611-codeinterpretermaxtotaluploadbytesperturn)                                   | `314572800`                             | 300MB，单轮总限制           |
| [`RequestTraceQueue:Capacity`](#91-requesttracequeuecapacity)                                                                    | `1000`                                  | RequestTrace 内存队列容量   |
| [`RequestTraceCleanup:Enabled`](#92-requesttracecleanupenabled)                                                                  | `true`                                  | 控制定时自动删除是否启用    |
| [`JwtValidPeriod`](#71-jwtvalidperiod)                                                                                           | `1.00:00:00`                            | 1天，JWT有效期              |
| [`JwtSecretKey`](#72-jwtsecretkey)                                                                                               | 自动生成（数据库管理）                  | JWT 签名密钥（见 7.2 节）   |
| [`Chat:MaxTransientRetries`](#81-chatmaxtransientretries)                                                                        | `5`                                     | 模型请求瞬态错误重试次数    |

---

## 1. 通用配置

本节介绍一些常用的配置项，这些配置项适用于大多数应用。

### 1.1 `--urls`

- **类型**：字符串（URL）
- **默认值**：`http://localhost:5000`
- **用途**：
  - 指定应用监听的 URL 地址和端口。
  - 可以指定多个地址，用分号分隔，例如 `http://localhost:5000;https://localhost:5001`。
  - 支持通配符绑定，例如 `http://*:5000` 或 `http://0.0.0.0:5000` 监听所有网络接口。

- **注意事项**：
  - 这是**非常重要**的配置项，用于控制后端服务监听的地址。
  - 在容器化部署时，通常需要设置为 `http://0.0.0.0:5000` 以允许外部访问。

- **环境变量写法**：`ASPNETCORE_URLS=http://0.0.0.0:5000`
- **命令行写法**：`--urls=http://0.0.0.0:5000`

### 1.2 `Logging:LogLevel:Default`

- **类型**：字符串
- **默认值**：`Information`
- **用途**：设置默认的日志级别。
- **可选值**：`Trace` | `Debug` | `Information` | `Warning` | `Error` | `Critical` | `None`
- **注意事项**：
  - 开发环境建议使用 `Debug` 或 `Information`。
  - 生产环境建议使用 `Warning` 或 `Error` 以减少日志量。

- **环境变量写法**：`Logging__LogLevel__Default=Information`

### 1.3 `Logging:LogLevel:Microsoft.EntityFrameworkCore.Database.Command`

- **类型**：字符串
- **默认值**：`None`
- **用途**：控制 Entity Framework Core 执行的 SQL 命令的日志输出级别。
- **注意事项**：
  - 设置为 `Information` 可以在日志中查看实际执行的 SQL 语句，便于调试。
  - 生产环境建议保持 `Warning` 或更高级别，避免敏感信息泄露和日志膨胀。

- **环境变量写法**：`Logging__LogLevel__Microsoft.EntityFrameworkCore.Database.Command=Warning`

### 1.4 `AllowedHosts`

- **类型**：字符串
- **默认值**：`*`（允许所有）
- **用途**：
  - 限制允许的 HTTP Host 头值，用于防御 Host 头注入攻击。
  - 可以指定多个主机名，用分号分隔，例如 `example.com;www.example.com`。

- **注意事项**：
  - 生产环境建议配置具体的域名，而不是使用通配符 `*`。

- **环境变量写法**：`AllowedHosts=*`

> 更多通用配置项请参考 [ASP.NET Core 官方配置文档](https://learn.microsoft.com/zh-cn/aspnet/core/fundamentals/configuration/)。

---

## 2. 前端地址与跨域

### 2.1 `FE_URL`

- **类型**：字符串（URL）
- **默认值**：`http://localhost:3001`
- **用途**：
  - 用于配置后端的 CORS 允许来源（允许前端跨域访问后端 API）。
  - 后端会将该值加入 `FrontendCORS` 策略的 `WithOrigins(...)` 白名单。
  - 代码位置：后端在启动时读取 `FE_URL`，缺失会抛异常（即必须配置）。

- **注意事项**：
  - 除了你配置的 `FE_URL`，后端还额外允许 `http://localhost:3000`（便于本地开发）。

- **环境变量写法**：`FE_URL=http://localhost:3001`
- **命令行写法**：`--FE_URL=http://localhost:3001`

---

## 3. 链接/ID 加密

### 3.1 加密密钥（由数据库自动管理）

- **类型**：无需用户配置（存储在数据库 `Config` 表）
- **默认值**：首次启动时使用密码学安全随机数自动生成
- **用途**：
  - 用于对系统中的自增整型 ID 做“URL 友好”的加密，并为匿名文件链接签名（例如分享链接、部分 API 路径参数）。
  - 密钥只在启动时从数据库加载一次并缓存，重启后继续沿用同一个密钥，因此登录状态和旧链接不会因为重启失效。
  - 密钥保存在 `Config` 表的保留项中，不能通过管理端全局配置 API 查看或修改。

- **从旧版本升级**：
  - 如果首次启动时环境变量/配置里仍存在自定义的 `ENCRYPTION_PASSWORD`（且不是旧占位字符串），会一次性导入数据库以保持兼容。
  - 旧的占位字符串会被忽略，改为自动生成随机密钥。
  - 手动更换/轮换该密钥会使旧的加密 ID、签名链接和现有登录 token 失效。

> 说明：`ENCRYPTION_PASSWORD` 环境变量已不再是必需配置，仅在数据库尚无密钥时作为旧版本迁移种子读取一次。

---

## 4. 数据库

### 4.1 `DBType`

- **类型**：字符串
- **默认值**：`sqlite`
- **用途**：指定使用的数据库类型。
- **支持值**：
  - `sqlite`（默认）
  - `mssql` / `sqlserver`
  - `postgresql` / `pgsql`
- **行为说明**：
  - 未配置时等价于 `sqlite`。
  - 配置为未知值会在启动时抛异常并终止启动。

- **环境变量写法**：`DBType=sqlite`
- **命令行写法**：`--DBType=sqlite`

### 4.2 `ConnectionStrings:ChatsDB`

- **类型**：字符串（ADO.NET 连接字符串）
- **默认值**：`Data Source=./AppData/chats.db`
- **用途**：指定数据库连接字符串。
- **行为说明**：
  - 该连接字符串**必须存在**；缺失会在启动时直接抛异常（`ConnectionStrings:ChatsDB not found`）。
  - 当 `DBType=sqlite` 且连接字符串为默认值 `Data Source=./AppData/chats.db` 时，如果当前目录不存在 `AppData`，后端会自动创建该文件夹，改善首次启动体验。

- **环境变量写法**：`ConnectionStrings__ChatsDB=...`
- **命令行写法**：`--ConnectionStrings:ChatsDB=...`

---

## 5. CodePod（Docker 容器底座）

`CodePod` 这组配置用于管理代码解释器沙箱所依赖的 Docker 容器创建、工作目录、输出截断等行为。

> 重要：当前版本的代码解释器工具链**默认假设工作目录为 `/app`**。`ArtifactsDir` 配置仍保留以兼容旧配置，但代码解释器不再自动扫描 `/app/artifacts`；交付给用户的文件由模型调用 `deliver_file` 显式完成。

### 5.1 `CodePod:IsWindowsContainer`

- **类型**：布尔值
- **默认值**：`false`（使用 Linux 容器）
- **用途**：
  - 指示是否使用 Windows 容器（默认使用 Linux 容器）。
  - 影响默认 Docker 端点、容器内部命令（如 keep-alive、mkdir、删除文件等）。

> **⚠️ 警告**：基于 Windows 容器的 CodeInterpreter 在 1.10 版本中未经测试，不建议开启此选项。

### 5.2 `CodePod:DockerEndpoint`

- **类型**：字符串或 `null`
- **默认值**：`null`（自动选择默认端点）
- **用途**：指定 Docker 服务端点地址。
- **行为说明**：
  - 未配置时会根据 `CodePod:IsWindowsContainer` 自动选择默认端点：
    - Windows 容器：`npipe://./pipe/docker_engine`
    - Linux/macOS 容器：`unix:///var/run/docker.sock`
  - **容器化部署注意**：如果 Chats 后端本身运行在容器中，需要将 Docker socket 映射进容器，并使用 root 权限：
    - 示例：`docker run -v /var/run/docker.sock:/var/run/docker.sock --user 0:0 ...`

### 5.3 `CodePod:WorkDir`

- **类型**：字符串（容器内路径）
- **默认值**：`/app`
- **用途**：容器的工作目录（Docker `WorkingDir`）。

### 5.4 `CodePod:ArtifactsDir`

- **类型**：字符串（相对于 `WorkDir` 的子目录名）
- **默认值**：`artifacts`
- **用途**：兼容保留的旧 artifacts 目录配置；代码解释器不再自动扫描该目录，最终交付改用 `deliver_file`。

### 5.5 `CodePod:LabelPrefix`

- **类型**：字符串
- **默认值**：`codepod`
- **用途**：
  - 生成容器名称前缀（例如 `codepod-xxxxxxxx`）。
  - 作为 Docker labels 的前缀，标识“由 Chats 管理”的容器，便于清理与筛选。

### 5.6 `CodePod:OutputOptions:MaxOutputBytes`

- **类型**：整数（字节）
- **默认值**：`8192`（8KB）
- **用途**：限制容器命令输出（stdout/stderr）的最大字节数，超过会触发截断（默认策略为保留首尾，并插入“输出已截断”的提示）。

- **环境变量示例**：`CodePod__OutputOptions__MaxOutputBytes=8192`

---

## 6. CodeInterpreter（代码解释器 / 沙箱策略）

`CodeInterpreter` 这组配置控制：默认使用的沙箱镜像、每次命令执行超时、会话空闲回收、网络隔离、资源限制，以及每轮可交付/附加的文件配额。

### 6.1 `CodeInterpreter:DefaultImage`

- **类型**：字符串（Docker 镜像名）
- **默认值**：`sdcb/code-interpreter:latest`
- **用途**：新建代码解释器会话时使用的默认镜像。

### 6.2 `CodeInterpreter:DefaultImageDescription`

- **类型**：字符串
- **默认值**：`Pre-installed with common packages, suitable for most daily tasks`
- **用途**：用于丰富系统提示词（告诉模型该镜像里有什么能力/工具）。

### 6.3 `CodeInterpreter:DefaultTimeoutSeconds`

- **类型**：整数秒或 `null`
- **默认值**：`300`
- **用途**：单次命令执行默认超时。
- **行为说明**：
  - `null` 表示“近似无限”（实现上会当作 24 小时）。
  - 最终会被夹在 `1..86400` 秒范围内。

### 6.4 `CodeInterpreter:SessionIdleTimeoutSeconds`

- **类型**：整数秒
- **默认值**：`1800`（30 分钟）
- **用途**：会话空闲多久算过期（用于设置会话的 `ExpiresAt`，并由后台清理服务回收容器）。

### 6.5 `CodeInterpreter:DefaultNetworkMode`

- **类型**：字符串
- **默认值**：`bridge`
- **用途**：新建会话默认网络模式。
- **可选值**：`none` | `bridge` | `host`

### 6.6 `CodeInterpreter:MaxAllowedNetworkMode`

- **类型**：字符串
- **默认值**：`bridge`
- **用途**：限制模型在调用工具时“可以请求的最大网络权限”。
- **规则说明**：允许的模式为：所有“等级不高于该值”的模式（`none < bridge < host`）。
  - 例如 `MaxAllowedNetworkMode=bridge` 时，允许 `none`、`bridge`，禁止 `host`。
  - 系统会在启动时校验：`DefaultNetworkMode` 不能高于 `MaxAllowedNetworkMode`。

### 6.7 `CodeInterpreter:DefaultResourceLimits`

- **类型**：对象
- **默认值**：
  - `MemoryBytes`: `2147483648`（2GB）
  - `CpuCores`: `2.0`
  - `MaxProcesses`: `200`
- **用途**：当创建会话时未显式指定资源限制，使用该默认值。
- **字段含义**：
  - `MemoryBytes`：内存上限（字节）
  - `CpuCores`：CPU 核数（可为小数）
  - `MaxProcesses`：进程数上限（Linux 容器生效；Windows 容器不支持该限制）

### 6.8 `CodeInterpreter:MaxResourceLimits`

- **类型**：对象
- **默认值**：全部为 `null`
- **用途**：作为“硬上限”，防止模型/工具请求超过你允许的资源。
- **行为说明**：
  - `null` 表示不限制（会被转换为 Docker 侧的“无限制/0”语义）。

### 6.9 `CodeInterpreter:MaxArtifactsFilesToUpload`

- **类型**：整数
- **默认值**：`50`
- **用途**：每轮最多允许通过 `deliver_file` 交付或 `view_image` 附加的文件数量。

### 6.10 `CodeInterpreter:MaxSingleUploadBytes`

- **类型**：整数（字节）或 `null`
- **默认值**：`157286400`（150MB）
- **用途**：限制单个通过 `deliver_file` 交付或 `view_image` 附加的文件最大大小。
- **行为说明**：`null` 表示不限制。

### 6.11 `CodeInterpreter:MaxTotalUploadBytesPerTurn`

- **类型**：整数（字节）或 `null`
- **默认值**：`314572800`（300MB）
- **用途**：限制“单轮对话”中所有通过 `deliver_file` 交付或 `view_image` 附加的文件总大小。
- **行为说明**：`null` 表示不限制。

---

## 7. 登录会话与 JWT

### 7.1 `JwtValidPeriod`

- **类型**：TimeSpan 字符串
- **默认值**：`1.00:00:00`（1 天）
- **用途**：控制用户登录后 JWT 的有效期。
- **行为说明**：
  - 若不配置该项，默认有效期为 8 小时。
  - 常见格式：`d.hh:mm:ss`，例如 `0.08:00:00` 表示 8 小时。

### 7.2 `JwtSecretKey`

- **类型**：无需用户配置（存储在数据库 `Config` 表）
- **默认值**：首次启动自动生成，重启后继续沿用。
- **用途**：JWT 签名密钥。
- **行为说明**：
  - 密钥持久化在数据库中，服务重启后不会再导致已有登录会话失效。
  - 如果首次启动时仍存在旧的 `JwtSecretKey` 配置值，会一次性导入数据库以保持兼容；否则自动生成随机密钥。

---

## 8. 聊天请求重试

### 8.1 `Chat:MaxTransientRetries`

- **类型**：整数
- **默认值**：`5`
- **用途**：控制文本模型请求在瞬态上游故障后的最大重试次数。
- **行为说明**：
  - 可重试 HTTP 状态码为 408、429、500、502、503 和 504。
  - 网络错误、I/O 错误和非用户主动取消导致的内部超时也会重试。
  - 仅在本次请求尚未产生任何输出片段时重试，避免产生重复输出。
  - 采用指数退避：1s、2s、4s、8s……最大 30s，并带 0~250ms 随机抖动。
  - 配置为 `0` 可禁用重试；负数会按 `0` 处理；不配置时使用默认值 `5`。

- **环境变量写法**：`Chat__MaxTransientRetries=5`
- **命令行写法**：`--Chat:MaxTransientRetries=5`

---

## 9. RequestTrace

### 9.1 `RequestTraceQueue:Capacity`

- **类型**：整数
- **默认值**：`1000`
- **用途**：限制 RequestTrace 内存有界队列（Channel）的容量。
- **行为说明**：
  - 队列满时采用 `DropWrite` 策略。
  - 配置为 `<= 0` 时，会回退到 `1000`。

- **环境变量写法**：`RequestTraceQueue__Capacity=1000`
- **命令行写法**：`--RequestTraceQueue:Capacity=1000`

### 9.2 `RequestTraceCleanup:Enabled`

- **类型**：布尔值
- **默认值**：`true`
- **用途**：控制 RequestTrace 自动删除后台任务是否启用。
- **行为说明**：
  - 启用时，后台服务每 30 分钟执行一次。
  - 每次执行会删除 `ScheduledDeleteAt <= 当前 UTC 时间` 的 RequestTrace 记录（使用 `ExecuteDeleteAsync`）。
  - 关闭时，不执行自动删除。

- **环境变量写法**：`RequestTraceCleanup__Enabled=true`
- **命令行写法**：`--RequestTraceCleanup:Enabled=true`
