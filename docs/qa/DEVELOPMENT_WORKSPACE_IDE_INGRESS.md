# 开发工作空间 IDE 入口

产品提交 `fc96221d` 将会话准入接到 BFF 的 IDE 启动接口及独立站点的 HTTP/WebSocket 转发。`d7b6476` 接受 Kestrel 验证过的 HTTP/2 扩展 CONNECT，使 Chrome 的远程文件通道能够继续工作。入口默认关闭。启用时由受信任的服务配置登记工作空间 ID、运行实例 ID 和专属 HTTPS Origin。面板与工作空间使用不同主机名或 IP。每个工作空间使用一个主机名，复用同一主机的不同端口会被拒绝。[ASP.NET Core WebSocket 文档](https://learn.microsoft.com/en-us/aspnet/core/fundamentals/websockets?view=aspnetcore-10.0#http2-websockets-support)

## 交接与授权

- 面板在原登录、当前开发资格和 CSRF 检查通过后签发 30 秒交接。表单提交至登记站点的 `/.well-known/whaledeck/workspace-session`，接收端验证面板 Origin 和专属站点。交接经 ASP.NET Data Protection 加密，兑换复核当前登录，PostgreSQL 决定单次使用。此凭据通过 POST 传递。
- 兑换后只在专属站点签发 `__Host-whaledeck.ide` Cookie，包含 Secure、HttpOnly、SameSite=Strict 和 Path=/。运行实例通过私有 Unix Socket 接收请求，上游不会收到浏览器 Cookie、面板 Cookie 或上游回写的 Set-Cookie。
- HTTP 和 WebSocket 建连时复核登录及工作空间租约，活动请求每 5 秒再次检查。当前授权丢失、工作空间停用或绝对期限到达会中止转发。跨来源写入、WebSocket Origin 不匹配、跨站点资源请求和 code-server 的内置端口代理路径会被拒绝。
- 唯一上游为 `/run/whaledeck/workspace-ide/<workspace-id:N>/<instance-id:N>.sock`。根和工作空间目录由 root 持有，目录禁止组和其他用户写入。Linux 通过已打开的文件描述符绑定 Socket inode，并复核 Socket 所有者及实际对端 UID 10001。

## 隔离验收

- 真正的 PostgreSQL、产品 BFF/转发代码和固定摘要 code-server 4.146.0 联测。当前权限由测试身份目录提供。鉴权、CSRF、非所有者、错误 Origin、其他工作空间、重复兑换和内置代理路径均按预期拒绝。Socket 路径变成符号链接后，正常授权仍无法接入。真实 HTTP 返回健康响应和工作台。
- WebSocket 建立后，分别由测试身份目录移除开发组、推进测试时钟越过期限、执行真实 PostgreSQL 空间停用事务，三次均断开长连接。首条连接显式使用 HTTP/2 扩展 CONNECT。
- Chrome 通过两个独立测试域名完成面板表单、HTTPS 兑换、Cookie 隔离与真实工作台 WebSocket。在强制 HTTP/1.1 和默认 HTTPS 条件下，分别修改并保存夹具文件，容器独立读回准确内容。早先的文件提供器失败及修复日志已归档。测试浏览器仅信任当次证书公钥。
- 6 项交接和注册回归通过。普通集成测试通过 843 项，7 项外部依赖专项按默认配置分开运行。入口提交 `fc96221d` 的本地原生 PostgreSQL 调度套件实际执行 1 项并通过，记录 121 个阶段且测试资源清理成功。上轮会话准入提交 `ef34c37a` 的 13 项 CI 已全部通过。[上轮 CI](https://github.com/leng125172-code/whale-deck/actions/runs/47794156774) · [入口提交 CI](https://github.com/leng125172-code/whale-deck/actions/runs/47797949438) · [HTTP/2 修正 CI](https://github.com/leng125172-code/whale-deck/actions/runs/47799140131)

本地私有证据保存在 `deploy/artifacts/development-workspace-ide-ingress-d7b647674bf7ff7f6ab7127fa549b98012dae545/`，24 个文件通过 SHA-256 复核，清单摘要为 `1cc21c0a66a846d5d3e42d5b59c927d233c3d2cf53a930935e3cf962acd3207c`。

## 部署接入边界

`DevelopmentWorkspaceIde__PanelOrigin` 指定面板的规范 HTTPS 地址。每个已核验的 IDE 实例使用 `DevelopmentWorkspaceIde__Targets__<序号>__WorkspaceId`、`InstanceId`、`Origin` 登记。对应实例使用现有只读宿主目录挂载提供 Socket，API 运行用户需要目录搜索权和 Socket 连接权限。部署入口须将准确的 HTTPS Host 与请求上下文传给 API，独立 IDE 域名的全部路径及 Upgrade 都走该入口。

需要在同一域名下替换实例时，使用 `DevelopmentWorkspaceIde__ManagedTargets__<序号>__WorkspaceId` 和 `Origin` 配置固定的空间与域名。空间 ID 和域名在两种登记方式之间也须唯一。受信任宿主进程在该空间的 Socket 目录中原子替换 root 所有的 `active` 链接。API 读取链接内容作为 32 位小写十六进制实例 ID，并只打开同目录下该实例的 `.sock`。目录不可由组或其他用户写入。无有效登记时，已配置的 IDE 域名拒绝所有请求。

签发、兑换和续租仍绑定具体实例。宿主替换或撤下登记时，旧会话 Cookie 无法用于新实例，已有连接在下一次租约复核时断开。可信宿主运行器仍需接入启动就绪后发布、退出后清理以及工作空间停止时的进程收尾。

## 宿主登记切换验收

`c7b484fa` 在真实 Gateway、Chrome、隔离 PostgreSQL 和两个固定摘要 code-server 实例上验证了同域名切换。第一个实例仍在运行时原子切换登记，旧 Cookie 请求返回 403，原 WebSocket 随租约复核断开。从 Vue 重新启动后读到第二个实例的独立工作树，第一个实例保留切换前保存的修改。删除登记后，IDE 域名返回不可缓存的 404。独立运行产品 API 再次确认，即使请求没有 Gateway 的专用标记，未运行 IDE 的域名也不会进入同路径的面板健康入口。目录可写、链接内容为路径或目标 Socket 缺失时均拒绝登记。

试验先后修正了夹具变量名重用、NGINX 读取临时证书目录的权限和浏览器测试请求的 DNS 路径。最终使用浏览器内的同源请求核验 Cookie 拒绝结果。夹具 Cookie 已脱敏，运行容器、内部网络和临时卷已清理。

同一固定摘要的 code-server 在独立容器中加载现有工作空间运行器的 seccomp 配置，使用 UID 10001、无网络、零有效 capability，Unix Socket 健康检查通过。此轮只验证启动和健康响应。可交互终端、宿主 Runner 的进程绑定和工作空间回收继续验收。 [候选提交 CI](https://github.com/leng125172-code/whale-deck/actions/runs/47805035376)

845 项普通集成测试通过，7 项专用原生检查由独立入口执行。8 项 IDE 专项零跳过。本地私有证据位于 `deploy/artifacts/development-workspace-ide-managed-c7b484faa54ad40db795e651a9e2fe70ecfdf519/`。19 个文件逐一通过 SHA-256 复核，清单摘要为 `e68b1dc627c58aa56552d77798583cc4b9fd9fb6201d4c77dcbc6813cb9935b8`。

## 运行器登记与撤下

`400235e5` 把 `code-server` 的 `ide` 任务加入 Vue、持久任务队列和签名的 Agent Runner RPC。工作空间须显式登记固定摘要的运行时。宿主只接受固定命令和固定镜像摘要，沿用磁盘投影、无网络、无新增权限、cgroup 预算及唯一活动任务。IDE 运行最长 30 分钟，取消沿用当前任务的 cgroup 回收。IDE 状态变化不生成构建或测试报告。

Runner 只在独立、有容量上限的注册挂载内准备 Socket。内核对端 UID 和本次工作负载 cgroup 须匹配，Unix Socket 的健康检查须返回成功。通过后将该 Socket 发布给受信任服务组，并原子替换 `active`。退出与回收清理自己的链接和暂存路径。若当前登记已属于替换实例，晚到的旧实例清理保持替换实例可用。挂载随宿主组件安装，按需启用。[安装与启用](../../deploy/install/README.md)

实际隔离容器在有上限的 tmpfs 中运行两个 code-server 进程。验证了就绪前无登记、错误 cgroup 拒绝、健康后发布、强杀旧进程后清理保留替换实例、正常退出撤下登记及共享文件系统拒绝。浏览器用例以隔离 API 回执验证 Vue 提交 IDE 任务、在运行页面等待登记及登记撤下后隐藏打开按钮。试验修正了镜像默认非 root 用户导致的夹具准备失败，以及 Element Plus 下拉框的重复文本定位。三项 Chrome 用例、23 项 .NET 专项、845 项普通集成测试、15 项本地 Runner 测试和 5 项安装器 CLI 检查通过。普通集成跳过 7 项专用原生用例，本地 Runner 跳过 5 项需要特权的用例。上一批 `c7b484fa` 的原生 PostgreSQL 回归实际执行 1 项，记录 121 个阶段并完成临时资源清理。[本批提交 CI](https://github.com/leng125172-code/whale-deck/actions/runs/47808462930)

本地私有证据位于 `deploy/artifacts/development-workspace-ide-runner-400235e57ab506bd1c6bd781e1f5edb139d6a03f/`。12 个文件通过 SHA-256 校验，清单摘要为 `ea99aebde00f0d63a164461eacce9d6e208398cdf35ef56b2fefcbd74ece1387`。

## 停用空间时关闭 Web IDE

`76ea6014` 将待关闭的 IDE 任务 ID 纳入停用计划摘要。确认时，在同一 PostgreSQL 事务里把空间置为 `Stopping`、请求取消该 IDE 任务并撤销工作空间会话。排队任务直接进入 `CanceledBeforeDispatch`，运行中的任务由 Worker 走既有签名取消和宿主回收流程。其他运行、导入、归档及尚无收尾证明的任务仍阻止停用。空间保持 `Stopping` 直到 IDE 任务结清，再应用既有宿主停用围栏。

真实 PostgreSQL 与产品 HTTP 测试覆盖旧计划拒绝、替换任务不受旧计划影响、确认幂等、会话原子撤销、尚未派发直接取消、运行中回执丢失与重试。模拟宿主取消回执丢失期间，宿主停用操作尚未执行，UI 持续展示等待确认状态。真实 Chrome 通过 6 项工作空间页面回归，其中新增用例验证停用计划提示、入口隐藏及进程结束后呈现已停用。首次浏览器轮次的隐藏控件点击失败已修正。845 项普通集成测试通过，7 项按专用入口运行的原生用例由普通套件跳过。[本批提交 CI](https://github.com/leng125172-code/whale-deck/actions/runs/47810321241)

本地私有证据位于 `deploy/artifacts/development-workspace-ide-lifecycle-76ea601497ff8c18b79653e4e3b2b379848f27c6/`。11 个文件通过 SHA-256 校验，清单摘要为 `914aa0d30cee9ad2635affb8fd55c4cc2eab560382f8d541e7054a5b0ab653f6`。上一批 Runner 提交 `400235e5` 的独立 PostgreSQL 回归通过 1 项，记录 121 个阶段并确认资源清理。

## KVM 实测签名启动、取消和宿主停用

以 `ed362c2c` 的标准宿主发布产物校验 SHA-256 后，在无网络的 Linux KVM 来宾运行真实 systemd 259、runc 1.5.3 和非 root WhaleDeck.Agent。固定摘要 code-server 经正式镜像导入器写入虚拟 PCIe NVMe。工作树使用实际 ext4 项目配额，IDE 登记使用产品提供的有容量上限的 tmpfs 挂载。

签名 Gateway 通过 Agent Unix Socket 启动 IDE。面板运行 UID 和受信组组合通过登记的 Unix Socket 读取到真实工作台。内核回读验证了 UID/GID 10001、实际工作负载 cgroup、CPU 与内存限额、`NoNewPrivs=1`、零有效 capability 和仅有回环接口。IDE 仍在执行时，宿主拒绝停用。签名取消后，原 cgroup、Socket、登记和 bundle 均消失，重复查询、取消及启动重放返回原取消回执。随后实际宿主停用返回 `Stopped` 和 epoch 2，原工作树内容保持。来宾正常关机。

上一批完整原生 PostgreSQL 检查发现，新增 IDE 夹具先写入会话历史，使旧的生命周期降级检查提前触发会话历史保护。`ebc6e793` 将 IDE 停用场景移到旧降级检查之后。聚焦 PostgreSQL 回归分别通过生命周期与会话历史两道降级保护，并保留 IDE 排队取消、正在运行的 IDE 回执和取消后停用的验收。修复提交的 GitHub Actions 原生 PostgreSQL 任务实际执行 1 项并通过，执行数和清理均已核对。[原失败 CI](https://github.com/leng125172-code/whale-deck/actions/runs/47810321241) · [修复后的原生 PostgreSQL CI](https://github.com/leng125172-code/whale-deck/actions/runs/47811913080/job/146604210534)

本地私有证据位于 `deploy/artifacts/development-workspace-ide-kvm-ed362c2ccb2393674410e4e0ec4412ba967ad4bf/`。22 个文件通过 SHA-256 校验，清单摘要为 `f782639aa20797b1c5450dceabbcf243fdaa87fd4393bf7666948133b6fcff67`。保留了夹具缓存位置、导入超时、Socket 探针转义和缓存重用的首次失败。

完整的浏览器到工作站自动启停、真实 Authentik、本地 IDE 接入、多语言调试与私有预览仍待验收。

## Web IDE 交互终端的 KVM 验收

用 `9170c086` 复现问题。真实 Chrome 进入签名启动的工作台，集成终端命令没有留下执行回执。来宾内核回读确认该 Runner 缺少私有 `/dev/pts/ptmx`。

`59b60440` 为固定摘要的 code-server 任务挂载独立 devpts，每个实例最多 32 个终端。设备策略只追加 PTY 多路复用器和对应从设备的读写权限，seccomp 只追加五个精确的终端控制请求。普通构建、测试仍使用原配置。实际来宾验证了 `/dev/ptmx` 指向本次实例的多路复用器，以及正向工作负载的 `NoNewPrivs=1`、零有效 capability 和仅有回环接口。权限回归比较了两份 seccomp 配置和设备规则。

Chrome 经仅绑定工作站回环的验收转发进入实际登记的 Unix Socket。信任隔离夹具目录后，从集成终端在项目配额工作树写入回执。来宾读回 `10001 /dev/pts/0`，确认文件所有者为 UID 10001，且当时仍运行的测试命令位于该 IDE 的 cgroup。工作负载活跃时，宿主拒绝直接停用。随后签名取消回收终端进程、cgroup、Socket、登记和 bundle。停用重试成功，原工作树内容保持。Chrome 与 QEMU 均正常退出，回环转发关闭。转发只用于这次 KVM 验收。工作站安装态的 HTTPS Gateway 与真实 Authentik 联测仍待进行。

本地 Runner 测试实际通过 16 项，5 项依赖宿主特权的用例跳过。独立容器加载相同 seccomp 配置，镜像随包 node-pty 启动后也返回 UID 10001 和 `/dev/pts/0`。修正了浏览器夹具未等待目录信任弹窗、来宾在终端写完前读到空回执的问题。私有证据位于 `deploy/artifacts/development-workspace-ide-pty-59b60440dc338ef5c8c7e2258c366d9de66f4f3b/`。21 个文件通过 SHA-256 核验，清单摘要为 `85488b5e086b34330a41f5e56d6e123931997ed639fbd35b6de9aa1cfe8c9435`。[候选提交 CI](https://github.com/leng125172-code/whale-deck/actions/runs/47815352156)

## Node.js 启动和附加调试的 KVM 验收

用 `33f9005b` 复验签名 Agent、systemd/runc、固定摘要 code-server 和实际 ext4 项目配额工作树。Chrome 通过工作站回环的验收转发进入登记的 Unix Socket。镜像随包 JavaScript 调试器启动 Node.js 进程，Chrome 在手动设置的断点处暂停，单步后写入仍未发生，继续后由来宾独立读回结果 `42` 和 UID `10001`。

附加测试先从集成终端启动 Node.js，再从 Chrome 选择附加配置。来宾先观察到工作负载回环监听，随后确认该命名空间内的 Inspector 连接就绪，浏览器才触发目标代码。程序在源码的 `debugger` 语句处暂停，单步移动后继续执行，来宾再次读回 `42` 和 UID `10001`。Chrome 验证 IDE 的两个代理路径均返回 403。Inspector 监听只出现在该工作负载的网络命名空间。签名取消回收实际调试进程、cgroup 和 Socket，宿主随后完成停用，原工作树内容通过核对。Chrome 和 QEMU 均正常退出，验收转发已关闭。

首轮附加在确认断点前就执行了目标代码，后续夹具增加了连接就绪门槛和源码暂停点。浏览器探针也修正了点击编辑器装饰层及瞬时不可见时读取暂停位置的问题。20 份私有证据文件位于 `deploy/artifacts/development-workspace-ide-node-debug-33f9005b5ba0dba7d7b29c638ed61f4eb8f8eb8b/`，SHA-256 清单摘要为 `867011f8c1c1577d212faac257644c41ecf35886b574612721e891a548abbd3c`。终端修复提交 `59b60440` 的 13 项 CI 任务均通过。物理工作站、真实 Authentik、本地 IDE、.NET/Python 调试和私有预览仍待验收。[终端修复 CI](https://github.com/leng125172-code/whale-deck/actions/runs/47815352156)

## Python 启动和附加调试的 KVM 验收

`095a97da` 增加 Linux x86-64 的可选 IDE 镜像。镜像基于固定摘要的 code-server，包含 CPython 3.13.18 和 debugpy 1.8.20。经校验的三份输入在无网络构建步骤中生成 OCI 归档，两次构建的归档字节一致。固定清单摘要为 `sha256:a11b7a72ac9ab85c844d04bab1aa9dff8467d1ad2236cb78216e90c0c6802ae8`，归档 SHA-256 为 `1fa13953d3d738b8ff04cf0bf32fd1bf658348782c53c6bb5731748ba2541df0`。宿主导入并复验摘要。错误输入在构建前被拒绝。[镜像构建、导入与配置](../../deploy/runtime-images/code-server-python/README.md)

真实 Chrome 通过仅限回环的验收转发进入 KVM 中由签名 Agent 启动的 code-server。启动调试和附加调试均在源码暂停、单步到下一行并继续执行。来宾从两份实际工作树结果读到 `42` 和 UID `10001`。先观察到已运行的 Python 目标监听和调试器连接，再触发附加场景的用户代码。监听位于工作负载的网络命名空间，IDE 两个代理路径均返回 403。签名取消清理目标进程、cgroup 与 Socket，宿主停用后核对原工作树。独立 Docker 用例通过同一镜像的 debugpy DAP 在第 2 行设置断点、单步到第 3 行并取得程序输出。

首轮暴露了 debugpy 的端点目录写入需求。Python 镜像的 Runner 只在该目录挂载一个 1 MiB、128 inode 的私有 tmpfs。KVM 验证了所有者、挂载限制及只读根文件系统。另一轮记录了 11 次进程或线程分配触顶和零 OOM。`b1bff927` 限制此配置的 Node 辅助线程池，在 2 vCPU、2 GiB 和 128 个任务上限下通过完整验收，`pids.events` 记录零次触顶。浏览器夹具改用调用栈行号确认单步。22 项本地 Runner 测试中通过 17 项，5 项需要宿主特权的用例跳过。

## .NET 启动和附加调试的 KVM 验收

`80ae614e` 增加 Linux x86-64 的可选 .NET Web IDE，锁定 code-server 4.146.0、.NET SDK 10.0.402 和 NetCoreDbg 3.2.0。正常构建入口与独立无缓存构建生成逐字节相同的 OCI 归档，并拒绝损坏的调试器输入。OCI 清单摘要为 `sha256:3aea9039bf65db1139e30795840422850bc461e50767f1bee927a2f162cb28da`，归档 SHA-256 为 `cdd3a92716829104137b564ab9109f4abde29fb5850bd88464113e8294f93da2`。Python 镜像迁移到同一导出脚本后，归档摘要仍与原验收一致。[.NET 镜像构建、导入与配置](../../deploy/runtime-images/code-server-dotnet/README.md)

真实 Chrome 在 KVM 中访问由签名 Agent 和正式 systemd/runc Runner 启动的工作台，从私有终端构建实际项目并生成 DLL 与 Portable PDB。启动与附加分别在第 17 行暂停、单步到第 18 行。执行前两个断点均拦住结果写入，继续后 KVM 从工作树读到 `42`、`zh-CN` 和文件所有者 UID 10001。附加目标已在同一工作负载 PID 命名空间内运行。运行中宿主拒绝直接停用。签名取消及回执重放通过，目标进程、cgroup、Socket、活动登记和运行束已清理。随后签名停用并复核原工作树内容。

基础镜像缺 ICU 时，SDK 无法运行托管构建。补入同一固定 SDK 镜像的 ICU 库后，真实构建及区域设置通过。移除 `/dev/shm` 的独立用例复现启动调试错误 `0x80070490`。正式运行器为该镜像挂载 4 MiB、128 inode、模式 `0700` 的私有 `/dev/shm`，KVM 核对了挂载限制、UID 10001、只读根文件系统、仅回环网络和零有效 capability。随后一轮默认构建启动常驻编译器并触碰任务上限。`a1d20da8` 使 .NET IDE 默认使用直接编译并关闭 MSBuild 节点复用。最后一轮在 2 vCPU、2 GiB、128 个任务上限下记录零次触顶。一次镜像解包和启动耗时超过夹具观察窗口，增大验收等待时间后完成整链。22 项本地 Runner 测试中通过 17 项，5 项需要宿主特权的用例跳过。上一轮 Python Runner 的 13 项 CI 全部通过。[.NET 提交 CI](https://github.com/leng125172-code/whale-deck/actions/runs/47830770752) · [Python 提交 CI](https://github.com/leng125172-code/whale-deck/actions/runs/47824096413)

本地私有证据位于 `deploy/artifacts/development-workspace-ide-dotnet-a1d20da879507683179e061a4e333748234b77cc/`。34 个文件通过 SHA-256 校验，清单 SHA-256 为 `a66302fbb80664d44d423f4e983c2b117de2760212a92bf2af1ff4ee040173df`。物理工作站、真实 Authentik、受控本地 IDE、私有预览及同一空间的 C# 和 Vue 组合验收仍待完成。

31 份私有证据位于 `deploy/artifacts/development-workspace-ide-python-b1bff92742b09bd8a481f5b4c3131ff77a3de5d8/`，SHA-256 清单摘要为 `81057158f4fb1285c8e8323f25e97313fbc1868382a0ae5bacb12979689f87ff`。物理工作站、真实 Authentik、本地 IDE、.NET 调试和私有预览仍待验收。
