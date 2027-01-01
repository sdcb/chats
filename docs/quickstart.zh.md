# Chats v2 快速上手

从 [v2 CI](https://github.com/sdcb/chats/actions/workflows/v2.yml?query=branch%3Av2) 下载对应系统和架构的 ZIP。解压后只需运行 chats 或 chats.exe。发布版已静态链接 SQLite，内嵌中英文前端。本开发版将每个库的建表脚本合并为一份基线，请使用全新数据目录。保留旧版程序及配套数据，勿用本版直接打开旧开发库或 1.x 数据库。

默认输出可读的启动信息和文本日志。可用 `chats serve --log-format json`、环境变量 `CHATS_LOG_FORMAT=json` 或工作目录的 `chats.json` 中的 `{"logFormat":"json"}` 切换为 JSON。命令行优先于环境变量，环境变量优先于文件。改为 `text` 即可恢复文本输出。

如果启动时提示端口已占用，先确认是否已启动 Chats。若其他应用占用了 5000，可运行 `chats serve --urls http://127.0.0.1:5050`，再访问 http://127.0.0.1:5050。同时运行多个实例时，请分别指定独立的 `--data` 目录。

## 从零发出第一条请求

1. 执行 `chats serve`，浏览器打开 http://127.0.0.1:5000。首次以 Admin 和 `data/admin.key` 中的随机密钥登录，在“我的账户”设定至少 12 个字符的密码。旧会话和初始化密钥随即失效，使用新密码重新登录。
2. 新增渠道，填写含版本前缀的基础地址及上游密钥，勾选实际支持的协议。新增逻辑模型并绑定到渠道，填写上游模型名。留空用户授权名单表示所有启用账号均可用。优先级高的渠道先用，同优先级按权重分配。
3. 在 Playground 选择模型和协议，设置系统提示、温度、输出上限和流式开关。编辑历史输入、重新生成或用左右箭头切换分支。更换设备后登录同一账号，在历史列表选取对话。请求详情可查看本次原始数据并复制 cURL，分享前请检查提示词与内容。
4. 所有用户（包括管理员）只能管理自己的 API 密钥。新建或从 New API 导入的密钥可以随时复制。旧版仅保存摘要的密钥不能再次复制。预付费账号请先充值。客户端使用 `Authorization: Bearer <key>` 或 `x-api-key`。支持原生 Chat Completions、Responses、Messages、Messages token 计数和模型列表。
5. 在“监控与并发”先设置影子策略观察，再切换执行模式。超限立即返回 HTTP 429 和 `Retry-After: 1`。影子记录表示假设策略生效将拒绝的请求。动态均分考虑最近 5 秒参与竞争的账号，不抢占已经在运行的流。

## 计费与恢复

管理员可在「站点设置 → 货币显示」选择或输入符号，并设置最多 0～6 位小数。发布后全站生效，已打开的页面可刷新查看。切换符号不换算金额，显示时的舍入不影响结算。Token 单价按百万 Token 计算，数据库和人工核销使用微单位，1 个计费单位等于 1,000,000 微单位。预扣是冻结额度，最终消费可能更高。流式 Chat 请打开 `stream_options.include_usage`。遇到上游缺失用量、断流等待核对情况，根据请求 ID 核对上游账单再核销，输入 0 释放冻结。不要直接修改流水。

~~~sh
chats doctor
chats billing pending
chats db backup gateway-copy.db
chats db backup playground-copy.db --chats
~~~

两个备份分别一致。要求同一时间点时先暂停写入。恢复时停服务，在新的空目录中将同一实例的两份备份分别放为 `gateway.db` 和 `chats.db`，设置 `CHATS_DATA` 后执行 `chats db migrate` 和 `chats doctor`。确认账号、对话及余额后再接入。旧文件名恢复仅适用于结构相同的数据库。

这是单实例 Alpha。数据库中含上游凭据与对话明文，请限制数据目录和备份的访问权限。外部部署需 HTTPS，反代应禁用流式缓冲。详见[运维手册](operations.md)和[测试说明](testing.md)。

## 个人工作区

概览、使用日志、用量统计和账单明细默认显示个人数据，管理员可切换到全部用户。点击密钥旁的统计按钮即可查看相应请求。用量统计支持 CSV 导出。右上角的模型广场（`/catalog`）无需登录，展示模型描述、有效协议能力和价格。默认展示有可用渠道且未限制用户的启用模型。管理员可在编辑模型时单独设置是否公开，公开展示不会改变调用权限。描述支持 Markdown，请勿填写内部信息。缓存节省仅估算有价格依据的记录。

启动和迁移默认生成 workspace.key，也可提前设置 CHATS_MASTER_KEY（32 字节随机数的 Base64 编码）。请妥善保管。成对快照会包含本地密钥文件，单库备份需另行保存密钥。恢复时先还原匹配的密钥。维护时可运行 `chats db rebuild-stats` 重建汇总。

## 迁移和上线前检查

运行 `chats migrate`，按[迁移向导](new-api.zh.md)选择 PostgreSQL 或 SQLite。建议先使用隔离副本和全新目录。确认摘要后自动导入并逐行验证。迁移会导入历史请求、可识别的账单并核对余额。上线前核对协议、密钥、计价和模型映射。

同一渠道可同时勾选 responses、ws、compact、chat 和 messages。反代需支持 WebSocket Upgrade。配置健康检查路径才会定时探测，完整测试会产生真实上游请求。可以先将渠道置于维护模式再测。

共享池按模型和渠道的交集匹配，留空表示全部。先用影子模式观察，再启用执行模式。队列长度、等待秒数都大于 0 时允许排队，超时或队满返回 429。原有五种范围的策略仍会直接拒绝。只运行一个接流量的实例。

在配置中设置 backupIntervalMinutes 开启双库定时快照，backupKeep 默认保留 7 份。diagnosticRetentionDays 只清理诊断数据和过期会话。两项默认关闭。可用 chats db snapshot 目录名 手动备份。跨库同一时点备份仍需暂停写入。

## 协议能力和显示密度

新建或编辑渠道，填写基本配置后切到「模型与能力」。可手输模型、从已绑定或已保存能力的模型中选择，也可点「发现模型」。无需先保存。探测立即发送真实请求，可能产生费用，部分测试会要求上游保存合成响应。一次最多选 32 个模型，服务进程最多同时运行 3 项检查。结果逐条显示，可随时停止或单项重测。

停止后保留已完成项。核对「保存后」一列再保存渠道，也可保存后直接绑定。放弃草稿不会改变路由。未知结果保留上次确认值，强制开关优先。探测凭据在当前实例最多保留两小时，过期或重启后需重测。修改地址或密钥会重置探测和覆盖设置，换地址时请更换或清除原密钥。

Responses 的 WebSocket、Compact、Remote Compaction V2、HTTP 状态续接分别判断。V2 通过 HTTP 验证压缩结果，WebSocket 上触发或回放压缩还需要 WebSocket 能力。绑定只能进一步收窄范围。并行工具调用仅供参考。Background 仅手动标记，网关不提供异步任务查询。

在「外观」选择跟随系统、浅色或深色，切换紧凑或标准密度及七种强调色。拖动抽屉左边缘可调宽，也可最大化。偏好按浏览器保存。点击外部或按 Esc 关闭，未保存的修改会提示确认。

带 IP 或非默认分组限制的密钥会自动停用并列入迁移报告。

## 首页与站点设置

访问 / 查看公开首页，点击「登录」进入控制台。管理员可在「站点设置」编辑品牌名、标题、副标题、接入说明、Base URL、Markdown 正文和页脚，选择预设色或自定义颜色。预览后点击「发布」，所有访客刷新即可看到。主图标固定。主题模式、桌面密度和语言仍由每位用户自行选择。点击控制台左上角的品牌名可返回首页。

Base URL 留空时显示访问者当前站点的地址。填写的地址仅供复制，不改变推理路由。请勿发布密钥或不宜公开的信息。正文支持 Markdown 链接、列表和代码块，不执行 HTML。New API 的首页会随其他数据自动导入，公开访问前请核对地址、链接和格式。

## 运行日志

服务启动后，控制台按请求显示方法、路由、状态、耗时和请求 ID。推理摘要还会显示用户名、模型和渠道。设置 chats.json 中的 logDetailed 为 true 可显示 Token、TTFT、TPS、费用、排队和重试。使用 `chats serve --log-format json` 可输出结构化日志。

管理员打开「运行日志」即可筛选、实时跟踪、展开详情和导出本页。点击请求 ID 查看同一请求的排队、上游尝试和最终结果。控制台和日志库都不记录请求正文、密钥或查询字符串。

~~~sh
chats logs -f
chats logs --since 30m --status 429
chats logs --kind inference --slow 5s
chats logs --request-id REQUEST_ID
chats logs latency --group-by user --since 1h --json
chats logs export --since 24h --format jsonl > events.jsonl
chats logs usage
~~~

默认在 data/logs.db 异步保留 14 天的诊断数据，容量目标 2048 MiB。可通过 logRetentionDays、logMaxMiB 和 logQueueCapacity 修改。写入失败或队列满时会告警并统计丢弃数量。备份仍只包含 gateway.db 和 chats.db。用量、对账和管理审计请以 gateway.db 为准。
