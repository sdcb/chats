# Chats v2 快速上手

这是面向本地试用的 Step 0。请准备一个新的数据目录，保留 v1 的原始数据库和配置。当前版本不会导入 v1 数据。

## Windows 单文件启动

1. 把嵌入版的 `chats.exe` 放进一个可写目录，双击运行。需要现代 Windows 自带的 `winsqlite3.dll`。无须安装 .NET、Node.js 或数据库服务。
2. 打开 http://127.0.0.1:5000 ，按照控制台提示找到 `data/admin.key`，将内容粘贴到登录框。该密钥具有完整管理权限，请勿发给客户端。
3. 添加一个可信的渠道。填写包含版本路径的 Base URL，例如 `https://api.openai.com/v1`，以及上游密钥。网关会在这个地址后追加 `/chat/completions`。
4. 创建对外模型名，例如 `coding`。输入和输出价格都按美元 / 百万 Token 填写。保留 0 可用于免费试用。
5. 将模型绑定到渠道，填写上游实际识别的模型名。多个绑定中，优先级数字较大的排在前面。停用渠道后，下一次请求会选择其余可用渠道。
6. 打开 Playground 试用。消息保留在当前页面，离开后清空。管理员请求也记录用量和费用。
7. 为客户端创建用户。预付费用户需要先调账增加余额，也可以选择不限额。创建 API 密钥后立即保存，完整密钥只显示一次。

客户端 Base URL 使用 `http://127.0.0.1:5000/v1`，模型名使用自己创建的名字。支持模型列表以及 Chat Completions 的普通 JSON 和 SSE。流式请求建议加上 `"stream_options":{"include_usage":true}`，并确认上游支持该选项。

## 构建与发布

在仓库根目录执行。需要 .NET 10 SDK、Node.js 24 和 C++ 编译工具链。

```powershell
dotnet publish src/Chats -c Release -r win-x64 -p:EmbedFrontend=true -o artifacts/single
dotnet publish src/Chats -c Release -r win-x64 -o artifacts/external
```

第一条命令生成的程序可单独复制。第二条需要同时带上 `wwwroot`。两者均自动运行 Vite 构建。已有前端产物时可以加 `-p:BuildFrontend=false`。

## 运维

默认数据目录相对于启动时的工作目录。长期运行建议通过 `CHATS_DATA` 指定绝对路径。设置 `CHATS_ADMIN_KEY` 后将使用外部密钥，取代文件密钥。

```powershell
$env:CHATS_DATA = 'D:\ChatsData'
.\chats.exe db migrate
.\chats.exe doctor
.\chats.exe db backup D:\Backup\chats-001.db
.\chats.exe serve --urls http://127.0.0.1:5000
```

备份命令支持运行中执行，目标目录需要存在。数据库含明文上游凭据，备份文件同样敏感。请单独保存管理员密钥。恢复时先停写，将备份复制到全新目录并命名为 `chats.db`，恢复管理员密钥，运行 `doctor` 后启动。

## 计费边界

- 每次结算在一个事务中写入使用日志、账户变动和小时汇总。余额以百万分之一美元存储，单次金额向上取整到该单位。
- 预付费账户只在开始请求时检查余额。并行或超长请求可能导致负余额，当前没有预扣款或硬限额。
- 仅成功且取得完整用量的请求扣费。未上报用量、超出观察缓冲区、取消或失败的请求都可能产生上游成本。使用日志用横线标识未知值，`doctor` 输出中的 `missingUsage` 可用于核对。
- 这是开发预览版。尚未提供完整计费保障、OAuth、公平调度或多协议支持，请勿直接对公网开放。
