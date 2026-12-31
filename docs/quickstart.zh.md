# Chats v2 快速上手

从 [v2 CI](https://github.com/sdcb/chats/actions/workflows/v2.yml?query=branch%3Av2) 下载对应系统和架构的 ZIP。解压后只需运行 chats 或 chats.exe。发布版已静态链接 SQLite，内嵌中英文前端。请为 v2 单独准备数据目录，勿指向 1.x 数据库。

默认输出可读的启动信息和文本日志。可用 `chats serve --log-format json`、环境变量 `CHATS_LOG_FORMAT=json` 或工作目录的 `chats.json` 中的 `{"logFormat":"json"}` 切换为 JSON。命令行优先于环境变量，环境变量优先于文件。改为 `text` 即可恢复文本输出。

## 从零发出第一条请求

1. 执行 `chats serve`，浏览器打开 http://127.0.0.1:5000。首次以 Admin 和 `data/admin.key` 中的随机密钥登录，在“我的账户”设定至少 12 个字符的密码。旧会话和初始化密钥随即失效，使用新密码重新登录。
2. 新增渠道，填写含版本前缀的基础地址及上游密钥，勾选实际支持的协议。新增逻辑模型并绑定到渠道，填写上游模型名。留空用户授权名单表示所有启用账号均可用。优先级高的渠道先用，同优先级按权重分配。
3. 在 Playground 选择模型和协议，设置系统提示、温度、输出上限和流式开关。编辑历史输入、重新生成或用左右箭头切换分支。更换设备后登录同一账号，在历史列表选取对话。请求详情可查看本次原始数据并复制 cURL，分享前请检查提示词与内容。
4. 普通用户可以管理自己的 API 密钥。新密钥只完整显示一次。预付费账号请先充值。客户端使用 `Authorization: Bearer <key>` 或 `x-api-key`。支持原生 Chat Completions、Responses、Messages、Messages token 计数和模型列表。
5. 在“监控与并发”先设置影子策略观察，再切换执行模式。超限立即返回 HTTP 429 和 `Retry-After: 1`。影子记录表示假设策略生效将拒绝的请求。动态均分考虑最近 5 秒参与竞争的账号，不抢占已经在运行的流。

## 计费与恢复

页面用美元，Token 单价按百万 Token。数据库和人工核销用微美元，1 美元等于 1,000,000 微美元。预扣是冻结额度，最终消费可能更高。流式 Chat 请打开 `stream_options.include_usage`。遇到上游缺失用量、断流等待核对情况，根据请求 ID 核对上游账单再核销，输入 0 释放冻结。不要直接修改流水。

~~~sh
chats doctor
chats billing pending
chats db backup gateway-copy.db
chats db backup playground-copy.db --chats
~~~

两个备份分别一致。要求同一时间点时先暂停写入。恢复时停服务，在新的空目录中将同一实例的两份备份分别放为 `gateway.db` 和 `chats.db`，设置 `CHATS_DATA` 后执行 `chats db migrate` 和 `chats doctor`。确认账号、对话及余额后再接入。从旧版 v2 升级前先停服务，保留同一实例的两份备份。启动或执行 `chats db migrate` 时，会根据表结构识别旧 PoC 的网关库 `chats.db` 并改名为 `gateway.db`，再将原对话库 `playground.db` 改为 `chats.db`。遇到重名冲突会停止，避免覆盖数据。旧的备份参数 `--playground` 仍可使用。回退请用升级前的备份。

这是单实例 Alpha。数据库中含上游凭据与对话明文，请限制数据目录和备份的访问权限。外部部署需 HTTPS，反代应禁用流式缓冲。详见[运维手册](operations.md)和[测试说明](testing.md)。

## 迁移和上线前检查

从 New API 迁移时先在隔离副本上执行[试算、导入和逐行验证](new-api.md)。使用全新目录。首次登录、改配置和发请求都会造成数据变化，务必先验证。迁移会写入期初余额。历史账单保留在原系统。相同地址只提示合并，管理员确认协议、密钥、计价和模型映射后再处理。

同一渠道可同时勾选 responses、ws、compact、chat 和 messages。反代需支持 WebSocket Upgrade。配置健康检查路径才会定时探测，完整测试会产生真实上游请求。可以先将渠道置于维护模式再测。

共享池按模型和渠道的交集匹配，留空表示全部。先用影子模式观察，再启用执行模式。队列长度、等待秒数都大于 0 时允许排队，超时或队满返回 429。原有五种范围的策略仍会直接拒绝。只运行一个接流量的实例。

在配置中设置 backupIntervalMinutes 开启双库定时快照，backupKeep 默认保留 7 份。diagnosticRetentionDays 只清理诊断数据和过期会话。两项默认关闭。可用 chats db snapshot 目录名 手动备份。跨库同一时点备份仍需暂停写入。
