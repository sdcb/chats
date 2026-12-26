# Configuration Guide (appsettings.json)

**English** | [简体中文](../zh-CN/configuration.md)

Chats reads configuration based on the .NET configuration system, with priority from high to low:

1. **Command-line arguments** (e.g., `--DBType=sqlite`, `--ConnectionStrings:ChatsDB=...`)
2. **Environment variables** (e.g., `DBType`, `ConnectionStrings__ChatsDB`)
3. **appsettings.json** (default configuration file)

> Tip: Nested configurations use double underscores `__` in environment variables to represent hierarchy, such as `ConnectionStrings__ChatsDB`, `CodeInterpreter__DefaultTimeoutSeconds`.

### Configuration Summary

| Configuration Name                                                                                                               | Default Value                           | Notes                                         |
| -------------------------------------------------------------------------------------------------------------------------------- | --------------------------------------- | --------------------------------------------- |
| [`--urls`](#11---urls)                                                                                                           | `http://localhost:5000`                 | Important, controls backend listening address |
| [`Logging:LogLevel:Default`](#12-loggingleveldefault)                                                                            | `Information`                           | Controls default log level                    |
| [`Logging:LogLevel:Microsoft.EntityFrameworkCore.Database.Command`](#13-logginglevelmicrosoftentityframeworkcoredatabasecommand) | `None`                                  | Controls SQL log output                       |
| [`AllowedHosts`](#14-allowedhosts)                                                                                               | `*`                                     | Restricts allowed Host headers                |
| [`FE_URL`](#21-fe_url)                                                                                                           | `http://localhost:3001`                 | Required, affects CORS policy                 |
| URL encryption key (DB-managed)                                                                                                  | Auto-generated on first run             | Encrypts IDs and signs file links (see 3.1)   |
| [`DBType`](#41-dbtype)                                                                                                           | `sqlite`                                | Supports sqlite/mssql/postgresql              |
| [`ConnectionStrings:ChatsDB`](#42-connectionstringschatsdb)                                                                      | `Data Source=./AppData/chats.db`        | Required                                      |
| [`CodePod:IsWindowsContainer`](#51-codepodiswindowscontainer)                                                                    | `false`                                 | Affects Docker endpoint and commands          |
| [`CodePod:DockerEndpoint`](#52-codepoddockerendpoint)                                                                            | `null`                                  | Auto-selects default endpoint when null       |
| [`CodePod:WorkDir`](#53-codepodworkdir)                                                                                          | `/app`                                  | Recommended to keep default                   |
| [`CodePod:ArtifactsDir`](#54-codepodartifactsdir)                                                                                | `artifacts`                             | Subdirectory relative to WorkDir              |
| [`CodePod:LabelPrefix`](#55-codepodlabelprefix)                                                                                  | `codepod`                               | Used for container naming and labels          |
| [`CodePod:OutputOptions:MaxOutputBytes`](#56-codepodoutputoptionsmaxoutputbytes)                                                 | `8192`                                  | 8KB, truncates when exceeded                  |
| [`CodeInterpreter:DefaultImage`](#61-codeinterpreterdefaultimage)                                                                | `sdcb/code-interpreter:latest`            | Default image for new sessions                |
| [`CodeInterpreter:DefaultImageDescription`](#62-codeinterpreterdefaultimagedescription)                                          | `Pre-installed with common packages...` | Enriches system prompt                        |
| [`CodeInterpreter:DefaultTimeoutSeconds`](#63-codeinterpreterdefaulttimeoutseconds)                                              | `300`                                   | null means approximately unlimited (24h)      |
| [`CodeInterpreter:SessionIdleTimeoutSeconds`](#64-codeinterpretersessionidletimeoutseconds)                                      | `1800`                                  | 30 minutes, session idle timeout              |
| [`CodeInterpreter:DefaultNetworkMode`](#65-codeinterpreterdefaultnetworkmode)                                                    | `bridge`                                | none/bridge/host                              |
| [`CodeInterpreter:MaxAllowedNetworkMode`](#66-codeinterpretermaxallowednetworkmode)                                              | `bridge`                                | Limits maximum network permissions            |
| [`CodeInterpreter:DefaultResourceLimits`](#67-codeinterpreterdefaultresourcelimits)                                              | See details                             | Memory 2GB/CPU 2 cores/Processes 200          |
| [`CodeInterpreter:MaxResourceLimits`](#68-codeinterpretermaxresourcelimits)                                                      | All `null`                              | null means no limit                           |
| [`CodeInterpreter:MaxArtifactsFilesToUpload`](#69-codeinterpretermaxartifactsfilestoupload)                                      | `50`                                    | Max files delivered/attached per turn         |
| [`CodeInterpreter:MaxSingleUploadBytes`](#610-codeinterpretermaxsingleuploadbytes)                                               | `157286400`                             | 150MB, single file limit                      |
| [`CodeInterpreter:MaxTotalUploadBytesPerTurn`](#611-codeinterpretermaxtotaluploadbytesperturn)                                   | `314572800`                             | 300MB, total limit per turn                   |
| [`RequestTraceQueue:Capacity`](#91-requesttracequeuecapacity)                                                                    | `1000`                                  | Request trace in-memory queue capacity        |
| [`RequestTraceCleanup:Enabled`](#92-requesttracecleanupenabled)                                                                  | `true`                                  | Controls whether scheduled auto-delete runs   |
| [`JwtValidPeriod`](#71-jwtvalidperiod)                                                                                           | `1.00:00:00`                            | 1 day, JWT validity period                    |
| [`JwtSecretKey`](#72-jwtsecretkey)                                                                                               | Auto-generated (DB-managed)             | JWT signing key (see section 7.2)             |
| [`Chat:MaxTransientRetries`](#81-chatmaxtransientretries)                                                                        | `5`                                     | Transient model request retry count           |

## 1. General Configuration

This section introduces some common configuration items that apply to most applications.

### 1.1 `--urls`

- **Type**: String (URL)
- **Default**: `http://localhost:5000`
- **Purpose**:
  - Specifies the URL addresses and ports the application listens on.
  - Multiple addresses can be specified, separated by semicolons, e.g., `http://localhost:5000;https://localhost:5001`.
  - Supports wildcard binding, e.g., `http://*:5000` or `http://0.0.0.0:5000` to listen on all network interfaces.

- **Notes**:
  - This is a **very important** configuration item used to control the backend service listening address.
  - In containerized deployments, it typically needs to be set to `http://0.0.0.0:5000` to allow external access.

- **Environment variable syntax**: `ASPNETCORE_URLS=http://0.0.0.0:5000`
- **Command-line syntax**: `--urls=http://0.0.0.0:5000`

### 1.2 `Logging:LogLevel:Default`

- **Type**: String
- **Default**: `Information`
- **Purpose**: Sets the default log level.
- **Possible values**: `Trace` | `Debug` | `Information` | `Warning` | `Error` | `Critical` | `None`
- **Notes**:
  - For development environments, `Debug` or `Information` is recommended.
  - For production environments, `Warning` or `Error` is recommended to reduce log volume.

- **Environment variable syntax**: `Logging__LogLevel__Default=Information`

### 1.3 `Logging:LogLevel:Microsoft.EntityFrameworkCore.Database.Command`

- **Type**: String
- **Default**: `None`
- **Purpose**: Controls the log output level for SQL commands executed by Entity Framework Core.
- **Notes**:
  - Set to `Information` to view the actual SQL statements in logs, useful for debugging.
  - For production environments, keep it at `Warning` or higher to avoid sensitive information leakage and log bloat.

- **Environment variable syntax**: `Logging__LogLevel__Microsoft.EntityFrameworkCore.Database.Command=Warning`

### 1.4 `AllowedHosts`

- **Type**: String
- **Default**: `*` (allow all)
- **Purpose**:
  - Restricts allowed HTTP Host header values to defend against Host header injection attacks.
  - Multiple hostnames can be specified, separated by semicolons, e.g., `example.com;www.example.com`.

- **Notes**:
  - For production environments, it's recommended to configure specific domain names rather than using the wildcard `*`.

- **Environment variable syntax**: `AllowedHosts=*`

> For more general configuration items, refer to the [official ASP.NET Core Configuration documentation](https://learn.microsoft.com/en-us/aspnet/core/fundamentals/configuration/).

---

## 2. Frontend URL and CORS

### 2.1 `FE_URL`

- **Type**: String (URL)
- **Default**: `http://localhost:3001`
- **Purpose**:
  - Used to configure the backend's CORS allowed origins (allowing frontend cross-origin access to backend APIs).
  - The backend adds this value to the `WithOrigins(...)` whitelist of the `FrontendCORS` policy.
  - Code location: The backend reads `FE_URL` on startup; missing it will throw an exception (i.e., it must be configured).

- **Notes**:
  - In addition to the configured `FE_URL`, the backend also allows `http://localhost:3000` (for local development convenience).

- **Environment variable syntax**: `FE_URL=http://localhost:3001`
- **Command-line syntax**: `--FE_URL=http://localhost:3001`

---

## 3. Link/ID Encryption

### 3.1 Encryption key (automatically managed in the database)

- **Type**: Not user-configurable (stored in the database `Config` table)
- **Default**: Automatically generated on first startup with a cryptographically secure random value.
- **Purpose**:
  - Used for "URL-friendly" encryption of auto-incrementing integer IDs and for signing anonymous file links (e.g., share links, some API path parameters).
  - The key is loaded once at startup and reused across restarts, so logins remain valid and old links stay recognizable as long as the database is kept.
  - The key is stored under a reserved key in the `Config` table and cannot be viewed or modified through the admin global-config API.

- **Upgrading from older versions**:
  - If a custom `ENCRYPTION_PASSWORD` is present in the environment/configuration on first startup and is not the old placeholder value, it is imported into the database once for backward compatibility.
  - The shipped placeholder value is ignored; a random key is generated instead.
  - Changing/rotating this key invalidates old encrypted IDs, signed links, and existing login tokens.

> Note: The `ENCRYPTION_PASSWORD` environment variable is no longer required and is only read once as a legacy migration seed when the database has no stored key yet.

---

## 4. Database

### 4.1 `DBType`

- **Type**: String
- **Default**: `sqlite`
- **Purpose**: Specify the database type to use.
- **Supported values**:
  - `sqlite` (default)
  - `mssql` / `sqlserver`
  - `postgresql` / `pgsql`
- **Behavior**:
  - When not configured, it's equivalent to `sqlite`.
  - Configuring an unknown value will throw an exception and terminate startup.

- **Environment variable syntax**: `DBType=sqlite`
- **Command-line syntax**: `--DBType=sqlite`

### 4.2 `ConnectionStrings:ChatsDB`

- **Type**: String (ADO.NET connection string)
- **Default**: `Data Source=./AppData/chats.db`
- **Purpose**: Specify the database connection string.
- **Behavior**:
  - This connection string **must exist**; missing it will throw an exception on startup (`ConnectionStrings:ChatsDB not found`).
  - When `DBType=sqlite` and the connection string is the default value `Data Source=./AppData/chats.db`, if the `AppData` directory doesn't exist in the current directory, the backend will automatically create it to improve first-run experience.

- **Environment variable syntax**: `ConnectionStrings__ChatsDB=...`
- **Command-line syntax**: `--ConnectionStrings:ChatsDB=...`

---

## 5. CodePod (Docker Container Foundation)

The `CodePod` configuration group manages Docker container creation, working directories, output truncation, and other behaviors that the code interpreter sandbox depends on.

> Important: The current code interpreter toolchain **assumes the working directory is `/app`**. The `ArtifactsDir` setting is kept for compatibility with existing configuration, but the code interpreter no longer scans `/app/artifacts` automatically; files are delivered to the user explicitly via the `deliver_file` tool.

### 5.1 `CodePod:IsWindowsContainer`

- **Type**: Boolean
- **Default**: `false` (use Linux containers)
- **Purpose**:
  - Indicates whether to use Windows containers (defaults to Linux containers).
  - Affects default Docker endpoint and container internal commands (e.g., keep-alive, mkdir, delete files, etc.).

> **⚠️ Warning**: Windows container-based CodeInterpreter has not been tested in version 1.10 and is not recommended for production use.

### 5.2 `CodePod:DockerEndpoint`

- **Type**: String or `null`
- **Default**: `null` (automatically select default endpoint)
- **Purpose**: Specify the Docker service endpoint address.
- **Behavior**:
  - When not configured, it automatically selects the default endpoint based on `CodePod:IsWindowsContainer`:
    - Windows containers: `npipe://./pipe/docker_engine`
    - Linux/macOS containers: `unix:///var/run/docker.sock`
  - **Containerized deployment note**: If Chats backend itself runs in a container, you need to map the Docker socket into the container and use root privileges:
    - Example: `docker run -v /var/run/docker.sock:/var/run/docker.sock --user 0:0 ...`

### 5.3 `CodePod:WorkDir`

- **Type**: String (container internal path)
- **Default**: `/app`
- **Purpose**: The working directory of the container (Docker `WorkingDir`).

### 5.4 `CodePod:ArtifactsDir`

- **Type**: String (subdirectory name relative to `WorkDir`)
- **Default**: `artifacts`
- **Purpose**: Legacy artifacts directory setting kept for compatibility; the code interpreter no longer scans it automatically and uses `deliver_file` for final delivery instead.

### 5.5 `CodePod:LabelPrefix`

- **Type**: String
- **Default**: `codepod`
- **Purpose**:
  - Generate container name prefix (e.g., `codepod-xxxxxxxx`).
  - Used as a prefix for Docker labels to identify "containers managed by Chats" for easy cleanup and filtering.

### 5.6 `CodePod:OutputOptions:MaxOutputBytes`

- **Type**: Integer (bytes)
- **Default**: `8192` (8KB)
- **Purpose**: Limit the maximum byte size of container command output (stdout/stderr); exceeding this triggers truncation (default strategy is to keep the beginning and end, inserting an "output truncated" message).

- **Environment variable example**: `CodePod__OutputOptions__MaxOutputBytes=8192`

---

## 6. CodeInterpreter (Code Interpreter / Sandbox Policy)

The `CodeInterpreter` configuration group controls: the default sandbox image to use, execution timeout per command, session idle reclamation, network isolation, resource limits, and the quota for files delivered or attached per turn.

### 6.1 `CodeInterpreter:DefaultImage`

- **Type**: String (Docker image name)
- **Default**: `sdcb/code-interpreter:latest`
- **Purpose**: The default image to use when creating a new code interpreter session.

### 6.2 `CodeInterpreter:DefaultImageDescription`

- **Type**: String
- **Default**: `Pre-installed with common packages, suitable for most daily tasks`
- **Purpose**: Used to enrich the system prompt (telling the model what capabilities/tools are available in this image).

### 6.3 `CodeInterpreter:DefaultTimeoutSeconds`

- **Type**: Integer seconds or `null`
- **Default**: `300`
- **Purpose**: Default timeout for single command execution.
- **Behavior**:
  - `null` means "approximately unlimited" (in implementation, treated as 24 hours).
  - Eventually clamped to the range of `1..86400` seconds.

### 6.4 `CodeInterpreter:SessionIdleTimeoutSeconds`

- **Type**: Integer seconds
- **Default**: `1800` (30 minutes)
- **Purpose**: How long a session is idle before being considered expired (used to set the session's `ExpiresAt`, and reclaimed by the background cleanup service).

### 6.5 `CodeInterpreter:DefaultNetworkMode`

- **Type**: String
- **Default**: `bridge`
- **Purpose**: Default network mode for new sessions.
- **Possible values**: `none` | `bridge` | `host`

### 6.6 `CodeInterpreter:MaxAllowedNetworkMode`

- **Type**: String
- **Default**: `bridge`
- **Purpose**: Limits the "maximum network permissions the model can request" when calling tools.
- **Rule description**: Allowed modes are: all modes "not higher in level than this value" (`none < bridge < host`).
  - For example, with `MaxAllowedNetworkMode=bridge`, `none` and `bridge` are allowed, but `host` is forbidden.
  - The system validates at startup: `DefaultNetworkMode` cannot be higher than `MaxAllowedNetworkMode`.

### 6.7 `CodeInterpreter:DefaultResourceLimits`

- **Type**: Object
- **Default**:
  - `MemoryBytes`: `2147483648` (2GB)
  - `CpuCores`: `2.0`
  - `MaxProcesses`: `200`
- **Purpose**: When creating a session without explicitly specifying resource limits, use this default.
- **Field meanings**:
  - `MemoryBytes`: Memory limit (bytes)
  - `CpuCores`: Number of CPU cores (can be decimal)
  - `MaxProcesses`: Process limit (effective for Linux containers; Windows containers do not support this limit)

### 6.8 `CodeInterpreter:MaxResourceLimits`

- **Type**: Object
- **Default**: All `null`
- **Purpose**: Acts as a "hard limit" to prevent the model/tools from requesting resources beyond what you allow.
- **Behavior**:
  - `null` means no limit (converted to Docker's "unlimited/0" semantics).

### 6.9 `CodeInterpreter:MaxArtifactsFilesToUpload`

- **Type**: Integer
- **Default**: `50`
- **Purpose**: Maximum number of files that can be delivered via `deliver_file` or attached via `view_image` per turn.

### 6.10 `CodeInterpreter:MaxSingleUploadBytes`

- **Type**: Integer (bytes) or `null`
- **Default**: `157286400` (150MB)
- **Purpose**: Limit the maximum size of a single file delivered via `deliver_file` or attached via `view_image`.
- **Behavior**: `null` means no limit.

### 6.11 `CodeInterpreter:MaxTotalUploadBytesPerTurn`

- **Type**: Integer (bytes) or `null`
- **Default**: `314572800` (300MB)
- **Purpose**: Limit the total size of all files delivered via `deliver_file` or attached via `view_image` in a "single conversation turn".
- **Behavior**: `null` means no limit.

---

## 7. Login Sessions and JWT

### 7.1 `JwtValidPeriod`

- **Type**: TimeSpan string
- **Default**: `1.00:00:00` (1 day)
- **Purpose**: Controls the validity period of JWT after user login.
- **Behavior**:
  - If this item is not configured, the default validity period is 8 hours.
  - Common format: `d.hh:mm:ss`, for example, `0.08:00:00` means 8 hours.

### 7.2 `JwtSecretKey`

- **Type**: Not user-configurable (stored in the database `Config` table)
- **Default**: Automatically generated on first startup and reused across restarts.
- **Purpose**: JWT signing key.
- **Behavior**:
  - The key is persisted in the database, so restarting the service no longer invalidates existing login sessions.
  - If an old `JwtSecretKey` configuration value exists on first startup, it is imported into the database once for backward compatibility; otherwise a random key is generated.

---

## 8. Chat Request Retry

### 8.1 `Chat:MaxTransientRetries`

- **Type**: Integer
- **Default**: `5`
- **Purpose**: Controls the maximum number of retries after transient upstream failures for text model requests.
- **Behavior**:
  - Retryable HTTP status codes are 408, 429, 500, 502, 503, and 504.
  - Network errors, I/O errors, and internal timeouts not caused by user cancellation are also retried.
  - Retries only occur before the request has produced any output, preventing duplicate streamed output.
  - Uses exponential backoff: 1s, 2s, 4s, 8s... up to a maximum of 30s, with 0~250ms random jitter.
  - Set to `0` to disable retries. Negative values are clamped to `0`. If omitted, the default is `5`.

- **Environment variable syntax**: `Chat__MaxTransientRetries=5`
- **Command-line syntax**: `--Chat:MaxTransientRetries=5`

---

## 9. Request Trace

### 9.1 `RequestTraceQueue:Capacity`

- **Type**: Integer
- **Default**: `1000`
- **Purpose**: Limits the in-memory bounded channel capacity used by request trace queue.
- **Behavior**:
  - Uses `DropWrite` mode when queue is full.
  - If set to `<= 0`, the service falls back to `1000`.

- **Environment variable syntax**: `RequestTraceQueue__Capacity=1000`
- **Command-line syntax**: `--RequestTraceQueue:Capacity=1000`

### 9.2 `RequestTraceCleanup:Enabled`

- **Type**: Boolean
- **Default**: `true`
- **Purpose**: Controls whether the RequestTrace scheduled auto-delete background task is enabled.
- **Behavior**:
  - When enabled, the background service runs every 30 minutes.
  - Each run deletes RequestTrace rows where `ScheduledDeleteAt <= current UTC time` (using `ExecuteDeleteAsync`).
  - When disabled, scheduled auto-delete is skipped.

- **Environment variable syntax**: `RequestTraceCleanup__Enabled=true`
- **Command-line syntax**: `--RequestTraceCleanup:Enabled=true`
