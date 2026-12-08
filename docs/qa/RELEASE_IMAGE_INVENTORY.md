# 发布包镜像清单与漏洞扫描验收

P4-05 的发布包入口使用归档摘要、依赖锁、应用版本和 OCI 清单摘要定位扫描对象。它以普通用户读取包内镜像，在新报告中保留原生扫描材料、清单和来源校验信息。运行方式见[发布包审计指南](../../deploy/security/README.md)。

## 真实发布包的软件物料清单

以 `dbd4acc8` 和 `120ebcdd` 的 730 项发布包验证。Syft 1.57.2 覆盖 4 个应用镜像、7 个依赖镜像和 1 个 Runner 镜像，得到 12 份 CycloneDX 和 12 份原生 Syft JSON。按镜像累计识别 2963 项软件包。逐份检查了归档内文件摘要、软件包数量及 OCI 清单摘要。进程跟踪记录为零次 IPv4 或 IPv6 连接。证据位于 `deploy/artifacts/release-image-sbom-dbd4acc8.GJCDJBv2`。

首次运行发现依赖锁已允许带标签的摘要引用，清单入口原先只接受 Runner 使用的引用语法。改用安装器现有的依赖引用范围并加入回归检查后，同包实测通过。

## 真实 PostgreSQL 镜像漏洞样本

Grype 0.122.1 读取已校验的 PostgreSQL 18.6 镜像清单，使用经官方源更新的 `v6.1.10` 本地数据库。实际返回 561 条软件包与公告的匹配，其中 237 条包含修复版本。用同一份实际输出验证了例外仅匹配指定清单摘要、公告和软件包，过期后仍列为待处理。跟踪记录无 IPv4 或 IPv6 连接。单镜像收据位于 `deploy/artifacts/release-grype-postgres.QiuD2F4l`。

Grype 提示部分 Go 二进制缺少函数符号，因而采用模块级匹配。扫描器诊断随报告保留，便于审查这些匹配。

## 全部发布镜像的组合报告

在同一发布包运行 `--syft-archive`、`--grype-archive` 和 `--grype-db` 的组合入口。12 个镜像完成 SBOM 与 Grype 扫描，按镜像累计 4875 条匹配，其中 2634 条包含修复版本。回读 62 个文件，验证条目完整性、文件摘要、Syft 和 Grype 引用的 OCI 摘要，以及修复汇总与各原始报告的匹配数量。数据库构建时间为 2026-12-08 06:21:43 UTC，归档和本地数据库的摘要已记录。组合入口的进程跟踪为零次 IPv4 或 IPv6 连接。证据位于 `deploy/artifacts/release-security-audit-dbd4acc8.E9f4M2CP`。

实际使用空的本地数据库目录验证了拒绝路径。入口在写入报告前拒绝，输出目录保持空白。

## 管理员阅览、下载和审计

运维方按报告 SHA-256 发布 ZIP。宿主安装器建立 root 管理的目录，Compose 只向 API 挂载该目录用于读取。管理员可以在「运行与监控」的「镜像审计报告」核对发布版本、镜像摘要、公告库时间和修复汇总。打开或下载报告时，API 以同一个已打开的文件描述符核对摘要。下载前写入现有审计表，记录操作者、报告和发布包摘要及请求追踪号。

使用上节生成的实际扫描 ZIP 和此前的 SBOM-only ZIP，运行了四项 HTTP 和文件读取测试。测试用 Kestrel 会话提供受控身份，审计行写入隔离的 PostgreSQL 18.6，并从数据库回读核对。验证管理员下载的字节与原包一致，普通用户、匿名、跨站和管理员撤权后的请求均被拒绝。对符号链接和文件名摘要不符的报告验证了拒绝。用无网络临时容器执行文档的发布步骤，核对 root 所有权、只读组权限，以及错误摘要和重复发布时原件保持的行为。日志位于 `deploy/artifacts/release-audit-publication.ytkxAt2Q`。

生产前端构建通过。Chromium 对 390 像素暗色布局和普通用户直达报告路由的两项测试通过，使用独立的浏览器接口夹具。首次浏览器测试发现卡片组件缺少注册，且开发预览使用固定管理员身份。补充局部注册后，改用生产预览验证角色守卫。另将报告列表调整为窄屏能直接查看版本和操作的布局。浏览器日志与截图位于 `deploy/artifacts/release-audit-browser.QtGMNOFf`。

## 管理员提交离线扫描任务

管理员只能指定已暂存归档的完整 SHA-256。API 在同一事务保存任务、事件、派发消息和审计。Worker 在派发前保存任务 ID。Agent 用带请求内容签名的短时权限调用固定宿主入口。系统服务使用独立 UID 和私有网络，同一时间仅运行一次扫描。完成后按报告 SHA-256 原子发布，任务记录同一摘要以便下载。

真实 Kestrel 和隔离 PostgreSQL 18.6 验证角色、Origin、CSRF、摘要校验、同键同请求复用、同键异摘要冲突和审计。向 Worker 注入 Start 回执丢失后，更换 Worker 租约持有者，再次核对原任务 ID、成功结果和终态审计。取消也使用原任务 ID，终态重试创建保留同一摘要的新任务。Chromium 在生产构建的 390 像素视口验证拒绝无效输入、回执丢失后复用请求键、打开准确任务和报告下载入口。浏览器使用独立接口夹具。

第一次无网卡来宾启动扫描时，严格 `umask` 创建的上层目录阻止专用账号执行扫描器，补齐上层目录的明确权限后复测。第二次来宾验证空能力集、独立网络命名空间、并发拒绝、任务 ID 与摘要绑定、运行中取消及清理。完整扫描到 Grype 校验时失败。安装流程补齐只读来源缓存的上层目录权限，每次扫描在自己的可写目录准备数据库副本。

对报告原子发布进行隔离进程故障注入。在改名后、控制进程写回终态前退出，目录仍只有一条正式记录。重新发布相同字节复用原 inode，同摘要名称的冲突内容保持原样。测试脚本、首次和复测失败摘录及 HTTP 验收记录存放于 `deploy/artifacts/release-scan-task.j12Renwf`。

第三轮从已停止的无网卡来宾磁盘创建独立覆盖层，安装 `a497df10` 的 Agent 服务和隔离扫描服务。通过 Unix 套接字以 `whaledeck` 组的普通测试用户发出实际 RPC。未签名请求被拒绝，签名请求通过缺包、取消先于启动和正常扫描检查。正常请求约 12 分 38 秒后完成，报告包含 12 个镜像与累计 4875 条匹配。读取 ZIP 重新验证归档 SHA-256、发布包摘要、修复汇总摘要和报告权限 `root:whaledeck/0640`，重复 Start 返回同一终态。来宾正常关机。报告摘要是 `5c9a12a0d6635288909802438c2e0ffe93d50ca9be6a391f0fc00651133c9d7c`。串口摘录和提交到来宾媒体的校验记录存放于同一证据目录。

该来宾验证实际 Agent、系统服务和扫描报告。完整安装态仍需用真实 Authentik 登录，从面板提交、查看任务并下载同一份新报告。

## 漏洞库校验与过期处理

无网卡 Ubuntu 来宾用保留副本验证了损坏 SQLite 库，并在来宾专用时钟设为 2026 年 12 月 15 日后验证了真实的 12 月 8 日漏洞库。实际 systemd 退出状态分别为 3 和 4，宿主任务回读分别获得 `RELEASE_SCAN_DATABASE_INVALID` 和 `RELEASE_SCAN_DATABASE_STALE`。两份终态均无报告摘要，重读请求返回同一终态，扫描清理后原有报告目录保持。

用当前有效数据库和 `4d0b7ecc` 的真实发布包执行新版扫描入口，在隔离网络命名空间生成 12 个镜像的清单，复核 4875 条匹配、发布包摘要和修复汇总摘要。报告摘要是 `52930b0f6321b2b46e9fbc0363a2e2440eda1f655ec25daf0ce24f6d8b4b9353`。31 项 Python 发布包测试和四项 gRPC 签名及收据测试通过。脚本、源文件摘要和系统服务串口记录在 `deploy/artifacts/release-scan-db-cases.bZeNbG1E`。

## 例外规则与任务绑定

无网卡 Ubuntu 来宾对同一真实发布包启动原生系统服务，从既有报告选取两个实际匹配作为测试规则，分别设置有效日期和已过期日期。宿主拒绝符号链接形式的规则。正常任务启动后，写入另一份源规则，任务仍使用已保存的原始副本。验证副本的属主和权限，并在终态确认临时副本已清理。

报告仍包含 12 个镜像和累计 4875 条匹配。有效规则匹配标记为例外，过期规则对应的匹配保持待处理，两处均保留原建议修复版本。报告摘要为 `d6b721e4508e7f9a6f26de84b01ae19c7551cd0327dca5d28bc7ccbf0f5c8aa5`，所用规则摘要为 `c525a7ecb7117cff34cde5b29e0599ea5ed7b9eb98654dbe2ec1eb2f2d23a1ac`。来宾关机后从输出盘独立读回 ZIP，并复核报告和规则摘要。

管理员详情页及下载审计包含例外规则摘要。使用真实来宾报告的 Kestrel 与 PostgreSQL 18.6 集成测试通过，并回读下载审计核对规则摘要。生产前端的窄屏 Chromium 检查、Python 测试和 .NET 测试通过。真实来宾报告、串口、源文件摘要和验证脚本索引位于 `deploy/artifacts/release-scan-exception.BOsjZGpM`。

## 安装态浏览器任务

在实际部署的 Ubuntu Server 来宾上，通过 Authentik 登录管理员会话，从镜像审计页面提交任务。第一个任务已进入 `ScanningRelease`，在网页提交取消后，Worker 依次报告 `CancellationRequested` 和 `Canceled`。第二个任务对相同归档运行后返回 `RELEASE_SCAN_EXECUTION_FAILED`。复制已关机的来宾磁盘后，读取原 systemd 任务日志，确认扫描任务因 Syft 无法完成 `database-mssql` 的清单而退出 1。该任务的报告下载和审计尚未取得通过证据。

同一 MSSQL OCI 摘要曾在前面的原生组合扫描通过。继续在相同隔离条件下单独复测该镜像，并采集有界脱敏的子进程诊断。浏览器、安装组件来源与登录验收见[无桌面来宾记录](INSTALLATION_HEADLESS_VM.md#authentik-登录模板权限)。失败任务的 systemd 日志摘录位于 `deploy/artifacts/install-authentik-permission.SvxAoHuk/scan-mssql-failure.txt`。

无网卡来宾在原有 3 GiB 和双核 CPU 配额下单独扫描同一 MSSQL 镜像，Syft 正常退出并识别 200 个软件包。随后在同一个来宾中顺序比较默认并发和两个目录分析工作线程。两轮镜像摘要、200 个包的身份与位置摘要均一致，单元峰值分别为 2,725,777,408 和 2,022,957,056 字节，均无 OOM 事件。第二轮可能受文件缓存影响。`e7b5c794` 固定 Syft 并发为 2，保留相同的目录分析器。`57f174d7` 额外记录失败子进程的退出码、信号或超时，并限制日志只记录固定上下文与进程状态。证据为 `scan-mssql-single-image.txt` 和 `scan-mssql-resource-comparison.txt`。

全量浏览器第一轮重试收到 OIDC 准备接口 409。改为先确认 Authentik 页面和 BFF 授权挑战可用后，真实管理员登录完成，但首次扫描提交收到 HTTP 503。下一轮等待 11 个容器和 Host Agent 就绪，并通过原页面以相同幂等键重试暂时不可用的提交。完整扫描、报告下载与落库审计仍待验收。

在已安装 `420d9f75` 和数据库平台 `5b7ffaf3` 的独立无桌面来宾中，加载 `6381e569` 维护宿主与 `e7b5c794` 扫描器后，真实 Authentik 登录建立了 BFF 管理员会话。浏览器两次扫描提交分别在 581 和 60 毫秒获得 202。第一个任务从 `ScanningRelease` 经 `CancellationRequested` 到 `Canceled`。第二个经 `DispatchingToAgent` 和 `ScanningRelease` 到 `Succeeded / Completed`，由原任务详情页下载报告。

下载 ZIP 的 SHA-256 为 `1e7a3e83bc0dae970e445c437813f24eca0453be63425355616d7b9233d88922`。PostgreSQL 中的原任务、接受审计、成功审计和下载各有一条，宿主保存的 ZIP 与下载摘要一致。独立解包验证 12 个镜像、4,875 条匹配、修复报告及 60 个镜像结果的 SHA-256，归档内文件与清单逐项相符。原归档摘要为 `de9460d08feeff3079c47c30e93544eaf63bcc4e88dd7cc677e0206a1d0f02f4`。收据、摘要、ZIP 及浏览器截图位于 `deploy/artifacts/install-authentik-permission.SvxAoHuk/installed-browser-*` 和 `installed-scan-job.png`。

## 同源发布包安装后验收

使用通过离线重启验收的 `f42502d0` 来宾副本，核对已安装的宿主组件、应用构件和扫描器来源。通过浏览器以 Authentik 管理员登录。首个任务进入原生扫描后在页面取消，Worker 记录为 `Canceled`。第二个任务执行成功，浏览器下载的 ZIP、宿主保存的 ZIP 与任务摘要一致。对下载 ZIP 执行完整性检查通过。

归档的 SHA-256 为 `5b4c664d4c850607cfde1da93dc071efb8a3482d885bcca1f59e93f7974ca25c`，下载报告为 `0f4e2ef8a049e7731872d820ad8172c6da0bde00354a908926c7a1d7d55d7a8e`。PostgreSQL 中与报告关联的任务、接受审计、成功审计和下载记录各一条。验收来宾正常关机。收据为 `deploy/artifacts/install-authentik-permission.SvxAoHuk/release-f42502d0-installed-browser-scan.json`。
