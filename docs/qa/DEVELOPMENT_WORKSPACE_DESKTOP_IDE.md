# 开发工作空间桌面 IDE

`27d1c995` 接通桌面 VS Code 与受管 Web IDE 运行中的工作树。安装扩展，在工作空间的 Web IDE 终端启动 `whaledeck-local-ide`。从桌面 VS Code 运行 **Whale Deck: Connect to workspace**，将扩展复制的挑战粘贴到同一工作空间运行记录的“配对 VS Code”对话框，再将面板的一次性配对信息粘贴回 VS Code。扩展使用 VS Code 的文件系统接口打开实际文件。[扩展与离线打包](../../deploy/local-ide/vscode/README.md) · [VS Code 文件系统接口](https://code.visualstudio.com/api/references/vscode-api#FileSystemProvider)

面板通过原 BFF、CSRF 和空间所有者权限签发 30 秒配对。桌面扩展必须持有与挑战匹配的校验值。兑换沿用 PostgreSQL 的单次事务，绑定当前登录、空间、运行及文件桥实例。桌面连接凭据保存在扩展进程内存，最长 10 分钟，空闲由既有租约回收。浏览器的 Origin、Cookie 和 Fetch Metadata 请求会被桌面入口拒绝。文件桥只接收绑定到当前工作负载 UID 和 cgroup 的 Unix Socket 请求。每次文件操作都重新核对有效登录和运行状态。

支持浏览目录、打开和保存普通文件及新建目录。文件大小上限为 512 KiB。保存比较读取时的版本，拒绝检测到的并发修改，再通过同目录暂存和原子替换发布内容。运行器复验文件仍受项目配额，桥不跟随符号链接，普通权限位随现有文件保留。桌面扩展的重命名与删除可在 Web IDE 完成。受控的桌面 DAP、远程测试及源文件调试联测继续实现。

## 隔离验收

- 真实 Chrome 在 HTTPS Gateway、当前生产 Vue、Kestrel 产品组件和 PostgreSQL 中申请连接。实际桌面 VS Code 使用临时 Xvfb 用户配置，从扩展打开原文件、编辑文本、调用编辑器保存，再从工作负载独立读回，执行权限位保持 `0751`。错误校验值、配对重放、越界符号链接和旧版本保存均被拒绝。另一端已保存的内容保留。数据库记录运行取消后，现有桌面连接的下一次文件读取被拒。
- KVM 中真实签名 Agent 与 systemd/runc 从 Web IDE 私有终端启动桥。独立来宾进程通过登记的 Socket 列目录并写入项目配额原树，越出工作树和改写 `0400` 文件的请求被拒绝。签名取消及停用撤下文件桥和运行登记，原工作树保留。两个正式宿主文件与验收来宾逐字节匹配。
- 离线打包两次得到字节一致、SHA-256 为 `6496afd5a1dc06637d49961eb2cf907e2eff1a88f91465903d503d40dead5480` 的 `workspace-desktop-0.1.0.vsix`。真实 VS Code 在隔离扩展目录安装并列出 `whaledeck.workspace-desktop@0.1.0`。11 项 IDE 授权测试、848 项普通 .NET 集成测试、18 项 Runner 测试与 4 项 Chrome 回归通过。普通集成与 Runner 套件分别跳过 7 项专用依赖测试和 5 项宿主权限测试。上一批私有预览的 13 项 CI 均通过。[桌面 IDE 提交 CI](https://github.com/leng125172-code/whale-deck/actions/runs/47840078910) · [私有预览 CI](https://github.com/leng125172-code/whale-deck/actions/runs/47835539689)

桌面夹具早期未能完成 Xvfb 下的启动和 TLS。使用独立 X11 配置、关闭夹具的代理设置，并只信任本次生成的测试证书后通过。验收使用隔离 BFF 登录身份，物理工作站、真实 Authentik，以及同一 C# 和 Vue 项目的端到端联测仍待完成。

23 份私有测试证据位于 `deploy/artifacts/development-workspace-desktop-ide-27d1c99520109530eafcf4555e4a53aef569599f/`。SHA-256 清单摘要为 `20e22a998b78bcd9b51ea40df944298be00e03dda66fe966a53b50520ed6b11b`，逐文件校验通过。

## 桌面 .NET 调试

`121a8afa` 复用固定 .NET IDE 运行镜像中的 NetCoreDbg。扩展连接原工作空间，在原工作树的源文件上设置断点。启动调试接受工作树内已构建的 DLL，附加调试核对工作负载内的 .NET 可执行文件、用户和工作目录。BFF 在每次 DAP 请求上复核当前登录和运行，工作负载通过私有 Unix Socket 承接已经授权的会话。一条通道绑定一次桌面配对，8 秒没有消息轮询或调试请求会关闭。撤销运行后会停止已附加的调试会话，并回收由调试器启动的程序。[扩展配置](../../deploy/local-ide/vscode/README.md#debug-net-from-the-desktop) · [DAP 规范](https://microsoft.github.io/debug-adapter-protocol/overview.html)

真实 Chrome 从测试 BFF 发起配对，桌面 VS Code 通过独立 HTTPS Gateway、Kestrel 和 PostgreSQL 调试已经构建的 .NET 10 程序。启动和附加均命中工作树内 `Program.cs` 第 12 行，查询调用栈并实际单步，继续后由工作负载读回 `42`。正常退出附加会话后，预先启动的目标进程仍在。另一场景在断点暂停时从数据库取消 IDE 运行，桌面 Session 收到结束事件，独立进程检查确认调试器启动的目标已回收。文件编辑、旧版本保存拒绝和配对重放防护同时复验。

真实签名 Agent、systemd 和 runc 在隔离 KVM 启动同一固定镜像。从 Chrome 的 Web IDE 终端构建含 Portable PDB 的实际项目，再通过已登记的 Unix Socket 验证启动与附加的断点、单步、调用栈、输出和跨会话拒绝。最后签名取消并核对 Socket 清除，宿主停用后原工作树仍可读。来宾桥脚本与 Git 提交逐字节匹配。

848 项普通 .NET 集成测试和 18 项 Runner 测试通过，分别跳过 7 项专用依赖测试和 5 项需宿主权限的用例。`workspace-desktop-0.2.0.vsix` 两次离线打包字节一致，在隔离 VS Code 扩展目录安装后核实版本。VSIX SHA-256 为 `7d4a905a903477dbb6b9c509fcf3318c26da2dd2896ca5eeb9570cf3635ac921`。20 份私有证据位于 `deploy/artifacts/development-workspace-desktop-dotnet-121a8afaadd49e85f3bc51ded8ad5ae0e2e5bd4b/`，清单 SHA-256 为 `1c05443e0315b939b8e3235e778b06a549bfcfe7eb653c8e4de85c85a8d7fc85`。桌面 Node.js、Python、远程测试、C# 与 Vue 组合联测及目标工作站与真实 Authentik 安装态验收继续。[本批 CI](https://github.com/leng125172-code/whale-deck/actions/runs/47842473911)
