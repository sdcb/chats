# 从 New API 迁入 Chats v2

先使用隔离副本演练。SQLite 用 .backup 或备份 API 生成一致性副本，避免遗漏 WAL 中已提交的写入。PostgreSQL 使用只读账号，通过受保护的环境变量 `CHATS_NEW_API_PG` 提供连接串，下面所有命令都去掉 `--sqlite backup.db`。不要把连接串放在命令行中。

```sh
chats migrate new-api --sqlite backup.db --analyze
chats migrate new-api --sqlite backup.db --generate-plan plan.json
```

分析检查必需表、列、数据量及常见阻塞项。退出码非零表示存在阻塞或执行失败。结构完整时，即使有业务阻塞也可能写出草稿，已有文件不会被覆盖。请核对配额换算、币种、渠道地址、协议、维护状态和模型价格。每项价格按每百万 token 对应的百万分之一货币单位填写。负值占位必须替换。请参考[示例方案](new-api.md#plan)。源站折扣及倍率需要人工复核。

```sh
chats migrate new-api --sqlite backup.db --dry-run ./candidate plan.json
chats migrate new-api --sqlite backup.db --apply ./candidate plan.json
chats migrate new-api --sqlite backup.db --verify ./candidate plan.json
```

正式迁移前暂停写入并等待结算完成，从最终快照重新演练。目标目录必须不存在。在首次启动、登录或修改配置前完成核对。保护好源库、方案、临时目录及目标库。核对余额、权限、密钥、模型映射和渠道后再接入流量。新账本使用期初余额，历史消费与发票仍在原系统。保留原系统用于回滚，切换后产生的新账务需要另行对账。

仅支持默认分组。启用中的双因素认证、订阅、多密钥渠道等会阻塞迁移。受限密钥默认阻塞，明确配置 `quarantineRestrictedKeys` 后仅以禁用状态导入。带请求覆盖的渠道必须维护。首个启用的 root 成为所有者。登录后旧密码哈希可能升级。具体限制见[映射说明](new-api.md#mapping-and-review)。

发布版首次运行会从同一 GitHub Tag 下载迁移器，每次执行前校验内置 SHA256，缓存于 `~/.chats/tools`。离线时将对应平台的工具绝对路径写入 `CHATS_MIGRATE_PATH`，或改名为 `chats-migrate` 放到主程序旁边，Windows 保留 .exe，Unix 需授予执行权限。使用 `chats migrate --offline new-api ...` 可禁止下载。未配对的开发构建及 Docker 镜像仅允许显式指定可信工具，并仅检查版本号。建议使用发布版 CLI 执行迁移。
