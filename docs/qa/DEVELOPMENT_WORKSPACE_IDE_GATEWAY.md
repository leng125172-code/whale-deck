# 开发工作空间 IDE 页面与 HTTPS Gateway

工作空间详情页通过 `X-Workspace-Ide-Origin` 获取已授权实例的独立站点。工作空间处于可用状态且当前登录属于所有者时，页面显示“打开 Web IDE”。点击后向 BFF 申请短时交接，核对 HTTPS Origin、固定兑换路径和票据有效期，然后在当前标签页使用表单 POST 兑换。Origin 发生变化时，页面保留当前视图并提示刷新。

## 启用配置

标准安装及覆盖发布在检测到 root 持有、权限为 `0600` 的 `/etc/whaledeck/https/gateway.env` 时，会加载本仓库的 `compose.workspace-ide.yml`。Gateway 绑定显式配置的地址和端口。API 的 TLS 监听只在 Compose 网络内使用，面板原有 HTTP/IP 入口继续使用既有监听。

```dotenv
WHALEDECK_HTTPS_BIND_ADDRESS=127.0.0.1
WHALEDECK_HTTPS_PORT=443
WHALEDECK_HTTPS_PANEL_HOST=panel.example.test
WHALEDECK_HTTPS_IDE_HOSTS=ide-one.example.test,ide-two.example.test
```

证书与密钥通过只读目录挂载。准备目录时为 Gateway UID 101 和 API 运行用户分别授予所需的读取权限。中继通过固定的内部证书名称 `api.whaledeck.internal` 验证 API，浏览器证书则覆盖面板域名和每个 IDE 域名。

| 目录 | 文件 |
| --- | --- |
| `/etc/whaledeck/https/gateway/` | `certificate.pem`、`key.pem`、API 颁发机构 `api-ca.pem` |
| `/etc/whaledeck/https/api/` | 内部 API 的 `certificate.pem`、`key.pem` |

API 中的 `DevelopmentWorkspaceIde__PanelOrigin` 和实例 Origin 应使用对应的完整 HTTPS 地址。使用非默认端口时在 Origin 内包含该端口。独立 IDE 域名的全部请求通过 Gateway 转发。未知 HTTPS 主机、IDE 主机的明文 HTTP，以及 Gateway 有记录而 BFF 缺少实例登记的请求都会被拒绝。API 以实际 TLS 连接确定协议，与浏览器传入的转发协议头隔离。

## 私有服务预览

为每个服务配置一个独立主机名。将这些主机名加入 Gateway 的 `WHALEDECK_HTTPS_IDE_HOSTS`，并加入浏览器证书。预览主机名与面板、IDE 和其他预览主机名均须不同。支持 HTTP 和 WebSocket 的 TLS 中继。面板和预览服务的连接凭据由 BFF 管理。

在 API 环境中登记托管 IDE 和所属的预览服务。以下是一个空间的前后端示例，替换 UUID 和域名。每个空间可分配 1 到 8 号预览槽。同一空间的服务名和槽号各自唯一。

```dotenv
DevelopmentWorkspaceIde__PanelOrigin=https://panel.example.test
DevelopmentWorkspaceIde__ManagedTargets__0__WorkspaceId=11111111-1111-1111-1111-111111111111
DevelopmentWorkspaceIde__ManagedTargets__0__Origin=https://ide-one.example.test
DevelopmentWorkspaceIde__PreviewTargets__0__WorkspaceId=11111111-1111-1111-1111-111111111111
DevelopmentWorkspaceIde__PreviewTargets__0__Service=frontend
DevelopmentWorkspaceIde__PreviewTargets__0__Slot=1
DevelopmentWorkspaceIde__PreviewTargets__0__Origin=https://frontend-preview.example.test
DevelopmentWorkspaceIde__PreviewTargets__1__WorkspaceId=11111111-1111-1111-1111-111111111111
DevelopmentWorkspaceIde__PreviewTargets__1__Service=backend
DevelopmentWorkspaceIde__PreviewTargets__1__Slot=2
DevelopmentWorkspaceIde__PreviewTargets__1__Origin=https://backend-preview.example.test
```

从本空间的 Web IDE 终端启动应用，让它们监听工作负载的 `127.0.0.1`。为开发服务器配置其预览主机名作为允许的 Host。例如 Vite 的 `server.allowedHosts` 应包含 `frontend-preview.example.test`。应用已监听后，在对应的 Web IDE 终端运行以下命令并保留进程。从同一空间的运行记录页面打开已就绪的服务。

```bash
whaledeck-preview 1 5173
whaledeck-preview 2 5180
```

宿主只登记本工作负载 UID 和 cgroup 匹配的 Unix Socket。重建预览 Socket 时产生新的实例 ID，重新从运行记录打开即可获取新票据。签发、兑换和续租同时校验所属空间、服务、实例和正在运行的 IDE 任务。预览 Cookie 限于专用主机，BFF 丢弃转发边界两侧的应用 Cookie 和认证头，并拒绝预览 Service Worker 注册。取消 IDE、撤去权限或票据到期均会撤销转发。

### 私有预览验收

`25705557` 的宿主代码在隔离 KVM 用真实签名 Agent、systemd、runc 和带项目配额的工作树启动。真实 Chrome 从 Web IDE 私有终端运行 Node 服务和 .NET 10 Kestrel 服务。独立来宾进程以服务组身份连接受管 Socket，分别读到两个服务的实际 HTTP 响应，复核对端属于同一工作负载 cgroup。伪装成 Socket 的文件与符号链接未登记。重新启动一个预览令其实例 ID 更换，另一服务继续可访问。签名取消撤下两个端点，工作空间停用后原工作树保持可读。

另一个隔离验证使用实际 HTTPS Gateway 镜像、当前生产 Vue 构建、Kestrel 产品组件和 PostgreSQL，使用测试身份以及两套真实 HTTP 服务。Chrome 通过面板 POST 兑换并进入两个独立 HTTPS 主机，后端实际收到了 PATCH 请求体。预览 Cookie 保持 `Secure`、`HttpOnly`、`SameSite=Strict`，面板凭据未到达上游，上游 Cookie 也未写入浏览器。无登录、未登记主机、请求跨来源写入、跨来源重定向和 Service Worker 分别验证了拒绝结果。持久化运行取消后，已建立的 WebSocket 关闭，后续 HTTP 请求返回 403。

4 项 Chrome 前端回归、847 项普通 .NET 集成测试及 18 项本地 Runner 测试通过。普通 .NET 套件跳过 7 项单独依赖入口，Runner 跳过 5 项需额外宿主权限的用例。夹具先后修正了非 root 服务读取程序集和 Gateway 读取测试证书的权限、工作空间 IDE 运行时登记和跨 Origin 探针的请求头。18 份本地私有证据通过 SHA-256 复核，位于 `deploy/artifacts/development-workspace-preview-25705557c6d095bbae3f10308f9659acfd2dfaa4/`，清单摘要为 `8fbb6ec5fee4f2d1a8a8c52450d4e55f8e9d70adbbd9023a841805b4ab2446c9`。物理工作站与真实 Authentik、受控本地 IDE 及同一项目的 C# 和 Vue 组合验收继续。[本批 CI](https://github.com/leng125172-code/whale-deck/actions/runs/47835539689)

## 隔离验证

产品提交 `75fccc1c` 从冻结源码构建 Gateway 与 API 镜像，两者的 OCI revision 标签均与完整提交一致。使用该 Gateway 镜像内的 Vue，Chrome 从工作空间详情点击“打开 Web IDE”，经证书校验的 HTTPS 转发与 BFF 产品组件进入工作台，通过 WebSocket 编辑保存。固定摘要 code-server 容器独立读回准确内容。联测使用真实 PostgreSQL 及隔离账号、DNS 和证书。Gateway 接受正确的 API 颁发机构，使用错误机构则返回 502。未登记主机、明文 IDE 请求及 Gateway 有记录而 BFF 缺少实例登记的请求均被拒绝。

同一提交的独立 API 镜像验证了旧 HTTP 健康入口和 Kestrel HTTPS 同时可用。TLS 上登记的面板 Host 返回 200，未知 Host 返回 400，登记的 IDE Host 进入 IDE 准入逻辑并拒绝无授权兑换。生产 Vue 预览通过 23 项 Playwright 工作空间测试，包含交接目标发生变化时留在原页面。开发服务器初次运行的 1 项空白页超时在生产预览重跑通过。隔离 PostgreSQL 专用回归执行并通过 1 项测试，记录 121 个原生验证阶段并确认清理。

首轮 CI 的安装器任务发现 HTTPS 改动提前了默认模式的 Compose 检查。修复提交 `e4fc00ea` 恢复既有安装顺序，并在 HTTPS 配置存在时于安装宿主组件前预检。11 项维护回归与 5 项安装器 CLI 检查通过，覆盖无效 Compose 配置拒绝和修正后重试。默认 NGINX 语法检查与可选 Compose 合并均通过。[首轮 CI](https://github.com/leng125172-code/whale-deck/actions/runs/47802176263) · [修复提交 CI](https://github.com/leng125172-code/whale-deck/actions/runs/47803252359)

本地私有证据位于 `deploy/artifacts/development-workspace-ide-gateway-75fccc1c1831beaf3f9b7e0df8897ecb72d13978/`。23 个文件通过 SHA-256 复核，清单摘要为 `e36d772a8ea97ebcfe267677cacdceb5283fcb0a19b3a8445fccc626d5c5ab23`。

运行实例的自动登记、宿主退出清理、真实 Authentik 部署和安装态工作站验收仍待完成。现有手动登记与 Socket 所有权约束见 [产品 IDE 入口](DEVELOPMENT_WORKSPACE_IDE_INGRESS.md)。
