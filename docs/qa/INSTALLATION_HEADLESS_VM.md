# 在线与离线安装的虚拟机验收

两种安装均从同一份 Ubuntu Server 26.04 amd64 基础镜像创建独立系统盘。来宾通过 KVM 启动，使用串口记录。早期来宾分别挂载 `/data` 和 `/dataNvme`，后续来宾将 `/dataNvme` 放在根文件系统上，以复现工作站布局。离线来宾用 `-net none` 启动，安装前确认只有 `lo` 且无默认路由。在线来宾经虚拟网络，从校验过测试 CA 的 HTTPS 端点下载同一个包。

## 已确认结果

| 候选 | 实际验证 | 结果 |
| --- | --- | --- |
| `d186576d` | 两个真实的浅 Git 快照、标准宿主产物、示例 PostgreSQL 镜像 | 712 个发布条目通过校验，两个提交可从本地归档恢复，708 个宿主校验和一致 |
| `e2ba01d7` / `ca650e65` | 正确摘要的 HTTPS 下载和本地归档读取，错误摘要的离线尝试 | 同一 2,265,896,960 字节包通过两种入口校验。错误摘要在 Docker 安装和 checkout 前被拒绝 |
| `e2ba01d7` / `ca650e65` | 两个干净来宾从包内安装 APT 前置项 | APT 在 `--no-download` 下拒绝本地包的路径。保留失败串口记录 |
| `f16590d6` / `ca650e65` | 两个新来宾安装 15 个本地包并载入全量镜像 | APT 显示需下载 `0 B`，Docker 29.10.1 和 Compose 5.8.1 可用。两轮各载入 11 个镜像并通过源修订和原生清单核对 |
| `f16590d6` / `ca650e65` | 6 核来宾启动 PostgreSQL，12 核来宾续跑 | Docker 拒绝 6 核来宾上的 8 核默认配置。改为 12 核、32 GB 后容器创建成功，日志定位到新卷为 root:root `0700`，PostgreSQL 降权后无法访问 |

`d4cfe570` 将首次 Authentik 凭据保存在 root 专用文件，使用固定镜像里的 Django 哈希器，并在网关就绪后应用图标和品牌。已在固定 Authentik 镜像执行原生哈希器，在实际 Compose 容器内核对了传入哈希的字节。数据库平台 `0eb270e7` 修正新 PostgreSQL 父挂载的目录模式，并按已核对的 UID/GID 创建新 Authentik 目录。

## 服务启动和重启诊断

`d4cfe570` 与 `0eb270e7` 的同包摘要为 `0188bced62dd9c6642ab9ec6d00c9e42fc898c6d3b3171d3634c3bf6dcd82026`。两台新来宾均达到六类数据库健康。在线来宾完成 Authentik 首次初始化、宿主安装、数据库迁移和三个 Whale Deck 应用容器启动，品牌同步在维护入口返回 HTTP 503 后退出。断网来宾的两个 Authentik 进程在冷启动健康窗口耗尽时未就绪，原轮保持失败。

在线来宾重启后复验 11 个容器健康、三个 systemd 服务运行和两个 HTTP 入口返回 200。用诊断副本通过本地网关验证了两个图标和品牌资源摘要，并核对应用绑定的整会话退出配置。PostgreSQL 查询返回 128 个应用表，Agent、MaintenanceHost 和三个运行容器的来源均与 `d4cfe570` 一致。诊断中误用 `--version` 启动的临时 Agent 已停止，最终二进制来源由 `--build-info` 读回，诊断来宾已关机。

`f07d5ade` 将首次品牌同步切到本地网关就绪后执行，图标内容由同一个回环端口匿名读回。数据库平台 `120ebcdd` 延长首次 Authentik 迁移的健康窗口。

### 同包续装

`f07d5ade` 与 `120ebcdd` 的 728 项发布包使用摘要 `153b7fe16731c4fc2e9e0458eb37fcdb4a5766b2c4b4251888095078eb2d466d`。两台干净来宾首次均达到八个数据库平台容器健康。随后 OIDC 初始化因为缺少 Authentik 默认的 `openid`、`profile`、`email` 映射而退出。

保留两台来宾原系统盘和数据盘，从各自原入口重跑同一份发布包。在线和断网两轮均完成迁移、品牌同步和 11 个容器健康检查，校验两个 HTTP 入口、两仓提交与在运组件来源，并正常关机。`dd8e4aa6` 增加首次安装的默认配置补齐及有上限的重试。新的干净来宾首次安装和完成后的重启继续验证。

### 默认 OIDC 配置修复

`dd8e4aa6` 与 `120ebcdd` 的完整包摘要为 `1f7b079a8b83ee33fd4b63d4979059b45d413fdf85dce94b64853d02b16b8d8b`。在线与无网卡的两台新来宾都完成 Authentik 初始化和数据库迁移。在线来宾首次安装、同包重跑和重启后的健康及来源检查均通过。重启期间记录到一次来宾内核 CPU 软锁定，约在开机第 460 秒完成核验，随后正常关机。

无网卡来宾首次安装期间 Worker 的 Docker 健康检查耗尽等待窗口，安装脚本退出，其他十个容器已健康。后续诊断轮在 Docker 启动后使用了只适用于安装前的网卡断言，因内部桥接设备存在而中止。下一候选改用虚拟机无网卡、来宾无物理网卡及无默认路由核对，在线与离线串行执行，以避免并发验收争用。原始结果保留于 `deploy/artifacts/install-headless-oidc.*`。

### 工作站存储布局

工作站的 `/data` 挂载在独立 HDD 上，`/dataNvme` 是 NVMe 根文件系统上的目录。`e356e1b3` 保留备份盘独立挂载要求，并按设备判定备份和运行目录是否使用不同文件系统。只读检查已在工作站核对两处设备。安装器仍要求两处文件系统使用率低于 85%。

干净无网卡来宾复现相同的挂载结构。共用备份文件系统的反例被拒绝。该提交生成的独立安装器使用已校验的 `dd8e4aa6` 全量包执行 `--prepare-only`。APT 实际安装包内依赖后启动 Docker，Compose 可用，两个项目尚未检出。本地证据位于 `deploy/artifacts/install-headless-layout.*`。

### 发布包标准填充

打包 `e356e1b3` 时，标准 USTAR 尾部跨过了一个记录边界，包含 10,752 个零字节。旧校验器拒绝了这份包。`39ae1289` 修正上限，同一份 2,265,917,440 字节归档的 728 项内容经独立安装器验证通过。回归也覆盖尾部额外追加数据的拒绝路径。

### 同包双模式首次安装、重跑与恢复

`39ae1289` 与 `120ebcdd` 的整包摘要为 `ca3eac97725cd5d567c6da640f0c9ec71ddb213f0397fa2fb64be1a636ef7898`。16 vCPU、32 GiB 的无网卡新来宾完成首次安装和同包重跑。两次均验证 11 个容器、两个 HTTP 入口、两个 OIDC 登录跳转、服务来源及数据库迁移。同包重跑前后校验了测试数据库记录、两处磁盘标记文件、运行配置和首次 Authentik 凭据的完整性。

首次重启后，11 个容器健康，两个 HTTP 入口返回 200。串口验收在首个内部 OIDC 登录跳转返回 503 时退出。保留原系统盘和数据盘再次启动，两个 OIDC 跳转和原测试数据均通过校验，随后清理测试记录及标记并正常关机。

相同基础镜像、相同 CPU 和内存配置的在线来宾，从测试 CA 信任的 HTTPS 入口实际获取两次同一发布包。首次安装和重复运行均通过。重启后在开机第 125 秒内，通过 11 个容器、两个 HTTP 入口、双 OIDC 跳转、数据库与两处磁盘数据保留核验。运行镜像和宿主二进制来源与发布包一致，随后正常关机。

诊断启动误用了首次安装的串口日志文件名。首次安装及重跑的记录已从来宾的持久化 cloud-init 日志提取，连同首次重启和诊断启动记录封存于 `deploy/artifacts/install-headless-final-layout.*`。

### 随包 Runner OCI 镜像

`dbd4acc8` 要求每个随包 OCI 镜像都在 `runtimes/references.lock` 中绑定摘要，两个安装入口共用现有 Runner 缓存导入器。将 PostgreSQL 18.6 的实际 OCI 镜像和引用锁加入已验证的 `39ae1289` 载荷，独立安装器通过 730 项归档内容的校验。

无网卡来宾用虚拟 PCIe NVMe 的 ext4 文件系统作为缓存。相同安装函数从只读媒体首次导入了固定摘要的 PostgreSQL 镜像，再次执行命中原缓存并重新验证。关机后从磁盘独立读回原生镜像、清单和架构收据。证据位于 `deploy/artifacts/install-runner-oci-native.*`。

随后以 `dbd4acc8` 和 `120ebcdd` 的同源组件制作完整 730 项发布包。无网卡新来宾从只读媒体首次安装通过，APT 需下载 `0 B`。实际安装器将 PostgreSQL 18.6 Runner 镜像及清单写入 NVMe 缓存。同包重跑返回 `replayed: true`，摘要和架构一致。来宾首次重启后在第 256 秒通过 11 个容器、两处 HTTP 入口、两路 OIDC 跳转、Runner 缓存收据和持久化校验。证据位于 `deploy/artifacts/install-bundled-runner-full.*`。

同一归档通过了 HTTPS 首装、同包重跑和首次重启。测试 HTTPS 服务收到两次有效下载请求，来宾分别于首轮第 1045 秒、第 1249 秒和重启后第 142 秒通过验收。每轮均核对 11 个容器、两路 HTTP 200、双入口 OIDC、NVMe Runner 镜像以及数据库和文件样本。重跑记录了 Runner 缓存命中，重启后再次核对了磁盘上的收据。两次 HTTPS 响应、归档校验收据和两个启动的串口摘录位于 `deploy/artifacts/install-online-full-dbd4acc8.*`。

### 跨版本离线升级

`6a772aa9` 的安装器支持通过随包历史在离线环境验证快进关系。实验从 `39ae1289` 的真实发布包恢复两个浅 checkout，再用 `dbd4acc8` 的完整应用历史执行预检、快进和重复执行。两个最终提交、模拟私有配置文件的摘要和 Git 对象连通性均通过检查。包含升级历史的完整包共验证 731 项内容。证据位于 `deploy/artifacts/install-upgrade-history.*`。

无网卡来宾从已经安装 `39ae1289` 的磁盘快照启动，以 `6a772aa9` 独立安装器执行一次完整的 `--upgrade --offline`。升级前验证了旧组件和持久化样本。升级后确认应用 checkout 和运行组件为 `dbd4acc8`，数据库 checkout 仍为 `120ebcdd`。维护账本记录了当前与上一版本，更新已完成且无待完成操作。首次重启后第 294 秒通过 11 个容器、两路 HTTP 200、双入口 OIDC、NVMe Runner 缓存、维护状态及配置、数据库和文件样本核验。升级输入、检查脚本与两次启动的串口摘录位于 `deploy/artifacts/install-upgrade-full-dbd4acc8.*`。

### 下载和解包前的检查

`b429fc77` 的独立安装器在 Ubuntu Server 无网卡来宾通过前置条件测试。测试文件系统占用 88% 时，在线和离线入口均在下载或解包前拒绝；安装锁被占用时拒绝并保留锁文件；锁为符号链接时拒绝且目标文件内容保持。条件满足后，离线入口调用发布包校验器并按预期拒绝缺失的归档。首两次来宾探针分别暴露了参数数组转义及错误提示断言问题，已修正探针并从干净磁盘重跑。串口摘录、来宾检查脚本及独立安装器摘要位于 `deploy/artifacts/install-preflight-vm.b429fc77.*`。

### 从上一发布包手动恢复

从通过升级验收的磁盘快照启动无网卡来宾，以 `b429fc77` 独立安装器使用 `--recover-previous --offline` 恢复 `39ae1289` 的完整 728 项发布包。首轮确认六个运行组件回到上一版本，Git checkout 保留在 `dbd4acc8`。恢复前后数据库容器 ID 和启动时间一致，数据库 schema 摘要、配置、SQL 数据和 HDD/NVMe 文件样本一致。相同归档重跑识别出已运行的目标版本，维护账本摘要保持。首次重启后第 368 秒，重新验证旧版本、11 个容器、两路 HTTP 200、双入口 OIDC、Runner 缓存、维护状态及持久化样本。归档校验收据、验证脚本及两次启动的串口摘录位于 `deploy/artifacts/install-manual-recovery-full.DvuwNB93`。

### 管理员扫描功能的发布候选

`4d0b7ecc` 与 `120ebcdd` 的发布包通过独立安装器和无网卡来宾的 731 项内容校验。从 `dbd4acc8` 磁盘快照原样升级时，数据库服务、迁移和宿主组件已启动，API 和 Worker 随后因读取 `/app/appsettings.json` 失败而重启。原镜像在独立容器以实际运行 UID/GID 重现权限错误。构建源采用 `umask 077`，配置文件在镜像里仍为 `root:root/0600`。

`420d9f75` 在镜像构建时明确设置发布文件的读取权限，容器运行身份和宿主凭据挂载沿用标准安装配置。从同样的 `0600` 源文件重建了四个镜像。使用各自的非 root 运行身份，API 和 Worker 实际读到配置，迁移器读到程序集，网关读到配置、运行时模板和首页。重新生成的发布包通过独立安装器的 731 项内容校验。初次升级失败、诊断、镜像读文件和新归档校验的记录位于 `deploy/artifacts/installed-release-image-modes.3BcllffB`。

修复包从中断的 `4d0b7ecc` 安装磁盘快照继续执行断网升级。安装器完成部署，随后核对 11 个健康容器、API、Worker、网关、Agent 和 MaintenanceHost 的实际修订，以及双入口 OIDC 跳转。后续验收脚本引用了上一轮已清理的业务样本清单并退出。保留已升级磁盘，补做本轮的重启留存和登录到扫描报告的验证。

### Authentik 登录模板权限

使用新的独立样本复验 `420d9f75` 的重启留存，文件内容和 PostgreSQL 行均能读回。接入浏览器后，OIDC 授权跳转进入了 Authentik，但最终登录页返回 HTTP 500。断网诊断副本重现了 8081 存活检查响应 200、同一入口登录页响应 500。服务端以 UID 1000 运行，日志记录访问 `/templates/if/error.html` 时发生 `PermissionError`。升级来宾实际读到模板挂载源是 `root:root/0700`。

数据库平台 `5b7ffaf3` 在启动 Authentik 前仅将模板挂载源目录设置为 `0755`，保持容器挂载只读。依赖健康检查让 Server 和 Worker 用镜像原运行身份验证 `/templates` 可遍历。保留 `420d9f75` 应用构件，换用修复后的数据库源码归档，独立安装器验证了发布包 732 项内容。失败诊断、归档摘要和断网升级脚本位于 `deploy/artifacts/install-authentik-permission.SvxAoHuk`。

同一故障磁盘的无网卡副本用正式离线入口成功升级到 `5b7ffaf3`。11 个容器健康，模板目录由 `0700` 改为 `0755`，两个 Authentik 容器保留 UID 1000 和只读模板挂载，三个运行配置文件保留 `0600`。8081 的登录页返回 200，两路 OIDC 跳转再次通过，归档重新暂存并复核 SHA-256，来宾随后正常关机。串口证据见同一目录下的 `offline-upgrade.txt`。继续用真实浏览器验收完整登录、取消任务和报告下载。

重启后再次读回独立文件与 PostgreSQL 样本。浏览器请求实际登录页、认证执行器和品牌资源均返回 200。验收脚本按 Authentik 的独立用户名、密码及中文授权页面逐步提交，通过 Authentik 登录及授权确认后，应用侧的 `/signin-oidc/internal` 回调返回 HTTP 503，浏览器随后回到登录页。应用会话及扫描业务验收仍待完成。浏览器两次记录分别为 `browser-login-diagnostic-after.txt` 和 `browser-proof-with-consent.log`。

同一系统的诊断副本再次复现回调 POST 在 5.62 秒收到维护页，API 日志显示此时取消的是 Authentik UserInfo 请求。MaintenanceHost 为内外两个回调 POST 配置 30 秒等待，存活检查保持 2 秒，其他网关路径保持原有 5 秒。67 项维护宿主单测通过。复现计时和脱敏服务端日志见 `browser-proof-timed-before.log` 和 `app-callback-diagnostic-before.txt`。

从 `ae606b89` 发布自包含的 MaintenanceHost 并加载到隔离来宾副本，核对宿主组件来源后，以真实浏览器从内外两个入口登录，均收到 OIDC 回调 302 和应用侧管理员会话。外部入口冷启动时授权 GET 曾收到一次维护页，浏览器重试后完成授权。应用、数据库构件在本轮分别为 `420d9f75`、`5b7ffaf3`。浏览器提交一个实际镜像扫描任务，在原生扫描执行后取消并读回 `Canceled`。第二个真实任务返回 `RELEASE_SCAN_EXECUTION_FAILED`，报告下载与审计行仍待验收。全量 .NET 单测 6,307 项通过。证据位于 `callback-candidate-install.txt`、`callback-external-browser.txt` 和 `callback-internal-browser-scan-result.txt`。

断网容器内使用同一上游程序复现了 6.5 秒的响应等待。旧 MaintenanceHost 的实际回调在 5.045 秒返回 503，新版本的内外两个回调在 6.510 和 6.505 秒返回 200。普通 GET 命中常规网关，身份入口仍由身份路由处理，存活检查在 2.032 秒返回维护页。初轮夹具让维护页的附加存活探测也等待，后续一次普通 GET 在来宾并行运行期间超过客户端观测窗口。最终复验让常规 GET 与维护页的附加探测立即响应，仅对两个回调 POST 和指定存活请求施加延迟。旧样本、最终计时及路由记录位于 `callback-proxy-transport`。

`ae606b89` 与 `5b7ffaf3` 的同源发布包及独立安装器已生成，归档 732 项内容验证通过。`ae606b89` 的 GitHub CI 13 项全部通过。新建无网卡来宾已启动首装，再按同一包复验重跑、重启及 HTTPS 在线安装。[同提交 CI](https://github.com/leng125172-code/whale-deck/actions/runs/48063044248)

无网卡首装读入全部 11 个锁定镜像，启动并确认 8 个数据库和身份服务容器健康。宿主安装完成后，随包 Runner 镜像导入以 `Rejected` 终止。该来宾的 Runner 缓存目录落在 virtio 根盘，未满足 PCIe NVMe 条件。直接改用 NVMe 根盘的尝试没有产生启动串口输出，已停止该验收来宾。复用先前通过的独立虚拟 PCIe NVMe 缓存盘布局，以同一归档继续两种模式，并在首装、重跑和重启各阶段核对 NVMe 挂载和固定镜像收据。`45598701` 使上述导入拒绝返回 `WORKSPACE_STORAGE_NVME_REQUIRED`，存储准入规则保持一致。首轮日志摘录为 `same-package-virtio-cache-rejection.txt`。

安装态扫描复测中，BFF 授权挑战已返回 302，但 Authentik 的 `GET /application/o/authorize/` 连续四次在约 5–6 秒返回维护页。`6381e569` 在 8081 身份入口仅对这一 GET 设置独立的 30 秒等待。断网回归使用同一个 6.5 秒上游响应，旧版本于 5.046 秒返回 503，新版本于 6.509 秒收到 302。身份 POST、其他身份 GET、8080 网关路由保留原路径，存活检查在 2.022 秒返回维护页。维护宿主 68 项、全量 .NET 6,308 项单测以及该提交的 13 项 CI 通过。应用该宿主组件的验收来宾中，浏览器经 Authentik 完成登录，BFF 确认为管理员，两次扫描提交均返回 202。第一个任务取消通过，第二个任务完成并通过下载报告、摘要及持久化审计校验。回归数据见 `authorization-proxy-transport/http-times.tsv`。[同提交 CI](https://github.com/leng125172-code/whale-deck/actions/runs/48073486771) · [浏览器与报告验收](RELEASE_IMAGE_INVENTORY.md#安装态浏览器任务)

同包 HTTPS 新装已完成下载和 732 项归档校验。该来宾接入独立 PCIe NVMe 后继续部署，SQL Server 在启动约 129 秒后被 Compose 判为不健康，安装停在数据库平台部署。诊断来宾以原盘为只读底盘，读取到两次 SQL Server 启动中止。第一次记录 `0xc0070102` 及 `0xC0000001`，第二次记录 SQLPAL 和 `errno 22`。数据库的三个绑定目录均为 `10001:0`、`0770`，日志目录中有中止产物，未生成 SQL Server errorlog。下一轮 HTTPS 新装采用相同归档、锁定镜像、来宾规格和盘布局，在其他验收来宾退出后启动，以核对故障能否复现。证据见 `same-package-online-sql-health-failure.txt`、`same-package-online-sql-diagnostic.txt` 与 `same-package-online-sql-startup-errors.txt`。

独立 HTTPS 新装复测使用同一归档，下载返回 200，归档在启动第 175 秒校验通过。SQL Server 2025 CU9 在容器启动约 36 秒后达到健康状态，数据库平台全部依赖随后通过。首次安装于启动第 1309 秒通过 11 个容器、双入口登录、精确组件版本、NVMe Runner 镜像与持久化样本检查。本轮未重现上一次 SQL Server 启动中止，原因仍未确定。第二次 HTTPS 下载返回 200，同包重跑在第 1580 秒通过，Runner 缓存返回 `replayed: true`。同一来宾首次重启于第 187 秒通过相同检查，随后正常关机。证据见 `same-package-isolated-https-first-install.txt`、`same-package-isolated-https-first-and-rerun.txt` 和 `same-package-isolated-https-reboot.txt`。

断网续装从原失败虚拟盘的独立覆盖层启动，添加同规格 PCIe NVMe 缓存盘。原归档实际导入 Runner 镜像并返回 `ready: true, replayed: false`，同包重跑返回 `ready: true, replayed: true`，PostgreSQL 镜像摘要与锁文件一致。两轮均验证 11 个容器、两处入口及 Authentik 登录页、精确组件版本、持久化样本和无物理网卡条件，分别在启动第 845 秒及第 1090 秒通过。此来宾第一次重启通过双入口 OIDC 后，验收单元以状态码 22 退出。验收中的登录页检查使用 `curl --fail`，当时未记录具体 HTTP 状态。等待超过 8 分钟后通过 ACPI 正常关机。随后从该原盘的独立覆盖层启动，原验收单元在第 406 秒完整通过。该单元运行结束后发起关机，附加诊断探针遇到服务退出，原盘的首次重启仍保留失败结果。证据见 `same-package-offline-resume-and-rerun.txt` 和 `same-package-offline-resume-reboot-diagnostic.txt`。

另一台全新的 Ubuntu Server 26.04 来宾以相同归档、PCIe NVMe Runner 缓存盘和独立备份盘断网首装。SQL Server 2025 CU9 在两轮均通过健康检查。11 个容器、双入口、OIDC、持久化样本和 Runner 镜像收据在启动第 1697 秒和第 1862 秒通过首装及同包重跑验收。第一次重启自第 387 秒通过同一组检查及精确组件版本核验，随后正常关机。证据见 `same-package-clean-offline-first-and-rerun.txt` 和 `same-package-clean-offline-reboot.txt`。

`23e50884` 在在线和离线共用的暂存阶段加入可用块检查。以同一 10 文件测试归档运行隔离 Linux 暂存测试。实际可用 32 KiB 的文件系统在解包前返回容量不足并保留空目录，实际可用 128 KiB 的文件系统成功暂存全部文件。33 项安装测试通过，使用该提交生成了新的独立安装器。此检查作用于解包阶段，线上下载仍先发生。证据见 `release-staging-capacity-native.txt`。

在线下载随后也加入暂存空间预算，预留归档和解包内容共存所需空间。以本机 HTTPS 服务、可信测试证书和 4096 字节预算复测，带长度和分块传输的等长响应均完整写入并通过 SHA-256 检查，两个超限响应均收到明确拒绝，503 响应也拒绝。回归测试另覆盖旧版 curl 不能拒绝未预告长度的响应时，由输出端限制写入量的路径。34 项安装测试通过。证据见 `online-release-download-budget-https.txt`。

包含两项暂存保护的同源候选包以 Whale Deck `f42502d0` 和数据库平台 `5b7ffaf3` 构建。Agent、MaintenanceHost、API、Worker、Gateway 和 Migrator 的版本标识均核对到相同的 Whale Deck 提交。独立安装器验证了 Ubuntu 26.04 amd64 归档的 732 项内容，整包 SHA-256 为 `5b4c664d4c850607cfde1da93dc071efb8a3482d885bcca1f59e93f7974ca25c`。归档已交给新的在线与离线来宾顺序验收，离线重启通过后再验证原安装组件的浏览器扫描和下载。证据见 `release-f42502d0-package-verification.txt`。[同提交 CI](https://github.com/leng125172-code/whale-deck/actions/runs/48085968696)

新版整包的全新在线来宾以同一独立安装器完成 HTTPS 下载和本机暂存，于启动第 258 秒通过归档校验。SQL Server 和数据库平台全部依赖先后达到健康状态。第 1339 秒通过首装，核对 11 个容器、双入口 OIDC 和登录页 HTTP 200、组件版本、NVMe Runner 镜像及持久化样本。第二次 HTTPS 下载返回 200，来宾第 1605 秒通过同包复跑并复用同摘要的 Runner 镜像。首次重启第 187 秒再次通过相同检查，重启验收单元退出状态为 0。证据见 `release-f42502d0-online-in-guest-verification.txt`、`release-f42502d0-online-first-install.txt` 和 `release-f42502d0-online-replay-reboot.txt`。

同一归档从本地只读介质交给无网卡的新来宾。来宾第 1619 秒通过首次安装，核对 11 个容器健康、双入口 OIDC 与两个登录页 HTTP 200、运行组件来源、NVMe Runner 镜像和持久化样本。第 1810 秒通过同包复跑。第一次重启第 315 秒再次通过相同的健康、登录和持久化检查，验收单元退出状态为 0，来宾正常关机。两次启动的来宾网络表均只报告回环接口。证据见 `release-f42502d0-offline-first-install.txt` 和 `release-f42502d0-offline-replay-reboot.txt`。

上述 `f42502d0` 归档的无网卡重启通过后，在独立来宾副本中验收已安装的扫描流程。真实浏览器以 Authentik 管理员登录，完成一次扫描取消和一次成功扫描，并下载与任务及审计记录摘要一致的 ZIP。见[原安装组件的浏览器验收](RELEASE_IMAGE_INVENTORY.md#同源发布包安装后验收)。

随后冻结含容器详情趋势的 Whale Deck `c7490878` 与同一数据库平台版本，重新构建六个发布组件。各组件的构建标识均对应 `c7490878`。独立安装器验证了新归档中的 732 项内容，整包 SHA-256 为 `91043aecc9d7e0bad5ab993d4ebd6ec1bf12f2620936dac5d5bcbafa4c9e7436`。从 `f42502d0` 的离线来宾副本执行本地介质升级，确认数据库容器身份保留，11 个服务容器与 Agent 就绪。真实管理员登录后，按完整 Docker ID 获得 CPU 超过 100% 和非零内存的持久化样本，非法 ID 返回 400，未登录请求返回 401。首次浏览器操作在定位详情按钮时超时，页面验收续跑。证据见 `release-c7490878-upgrade-and-native-container-api.txt`。

独立的 HTTPS 升级与手动恢复验收首次停在升级前的持久化核对。基线来宾完成上一轮重启后曾清理验收样本，升级脚本读取其校验清单时报文件不存在。此时已经确认基线 11 个容器健康，测试 HTTPS 服务的探测返回 200，升级命令尚未执行。重试使用新来宾副本，在基线核对时生成样本，经过升级重启继续保留，由恢复后的最终重启检查负责清理。原失败串口日志和新验收日志分别保留。

使用新样本的重试已从 `ae606b89` 经 HTTPS 升级到 `f42502d0`。归档下载返回 200，安装器通过归档与来源校验。升级后和重启后均通过组件来源、服务健康、OIDC 与持久化样本检查。重启来宾第 275 秒报告验收通过并正常关机。随后在同一个来宾状态上启动手动恢复验收。证据见 `release-f42502d0-https-upgrade-reboot.txt`。

该来宾首次执行和重复执行 HTTPS 手动恢复均成功，分别在启动第 655 秒与第 736 秒通过。两次获取旧归档均返回 HTTP 200。实际运行版本恢复到 `ae606b89`，保留 `f42502d0` 的源码检出。验收核对了恢复记录、数据库平台版本、数据库结构、数据库及 Authentik 容器标识与启动时间、持久化样本和 Runner 缓存。

恢复后的首次重启在第 93 秒被版本探针拒绝，错误为 `PLATFORM_REVISION_UNPROVEN`。该轮验收先执行版本探针，再等待应用容器健康。复测以原虚拟磁盘为只读底盘，先检查容器、应用和 Authentik 就绪，再执行同一版本探针。11 个容器、双入口登录和持久化样本在第 292 秒通过就绪检查。复测确认八个数据库及 Authentik 容器保留了标识，启动时间更新为本次来宾启动后的时间。第 299 秒通过版本探针、恢复记录、数据库结构、持久化样本及 Runner 缓存的最终检查，第 311 秒正常关机。证据见 `release-f42502d0-https-manual-recovery.txt` 与 `release-f42502d0-https-recovery-reboot.txt`。

2026-12-08 只读复核物理工作站，运行目录和暂存目录均落在使用率 97% 的 NVMe 根分区，独立 HDD 备份分区为 9%。按当时 `df` 的已用与可用块计算，根盘至少需释放 112.73 GiB 才能达到低于 85% 的安装门槛。宿主代理与维护服务仍在运行。物理工作站安装、升级和恢复验收继续待条件。证据见 `physical-workstation-install-preflight-20261208.txt`。

## 冷启动后的会话确认

`c7490878` 的一次来宾运行在 OIDC 回调成功后遇到会话读取 HTTP 503，页面退回登录入口。后一次来宾的会话读取耗时 3.225 秒并取得管理员会话，随后容器列表和资源采样请求返回 HTTP 503。两次运行均未取得真实容器详情的通过证据。

前端在初始会话读取超时，或收到 HTTP 502、503、504 时，最多追加一次有界的会话读取。持续无法确认时，登录页提供会话复查操作，成功后通过权限守卫返回原入口。生产构建的 13 项浏览器用例覆盖单次 503、持续 503 后复查，以及匿名或权限不足的访问。

包含修复的 `56215418` 候选包沿用数据库平台 `5b7ffaf3`，独立安装器核验 732 项文件，整包 SHA-256 为 `b92027becd04011d6eb7ebacf610d4bebb641675ad7cf28464354e2caec04e75`。以已安装 `f42502d0` 的无网卡验收磁盘为底盘，在隔离来宾中使用离线归档升级。来宾第 645 秒核验归档，第 926 秒就绪。独立浏览器从容器深链接完成真实 Authentik 登录与 OIDC 同意，返回原路由。随后独立会话读取在 18 毫秒内返回管理员身份，容器列表在 43 毫秒内返回，两者均为 HTTP 200。本轮未触发会话重试路径，临时 503 及手动会话复查由生产构建的浏览器夹具覆盖。

安装态容器详情通过真实 Worker 采样与 PostgreSQL 历史读取。按完整容器 ID 返回 CPU 和内存，单序列最多 61 点。测试容器页面显示 CPU 200.7%、内存 1.3%。无匹配的完整 ID 成功返回空列表，格式错误的 ID 返回 HTTP 400，匿名读取返回 HTTP 401。容器经真实 Docker 停止后，当前值切换为未运行状态，历史曲线保留。390px 浅色与 1440px 深色浏览器布局通过。来宾第 968 秒正常关机。证据见 `release-56215418-installed-container-trends.txt` 和 `release-56215418-installed-container-trends.json`。

## 酒馆角色与 Authentik 组授权

以已安装 `f42502d0` 的离线验收磁盘为底盘，启动独立 Ubuntu 26.04 amd64 来宾。来宾先在自有 Authentik 中建立一个测试组和三个普通用户，并配置酒馆使用组。使用独立安装器离线升级至 `64c95e15`。归档 SHA-256 为 `845433dc1ca02e5c4bdb6db87b4e8835b2c012f728405c0ead17ed4bb0009596`，732 项文件通过独立校验。来宾于第 945 秒校验归档，第 1253 秒通过 11 个容器和宿主代理的就绪检查，数据库平台仍为 `5b7ffaf3`，PostgreSQL 容器标识保持一致。

三名测试用户通过真实 Authentik 登录，从早期酒馆深链接回到角色页。两名组内用户各自创建私有角色，互读对方已知角色 ID 返回 HTTP 404。组外用户可以完成登录，调用酒馆接口返回 403，匿名请求返回 401。安装态页面验证了创建、改名、复制、删除，以及角色字段和备选开场白的持久化结果。随后移除第一名用户的组成员身份，其原会话读取角色返回 403，页面清除此前可见的角色。另一名用户的角色读取维持 200。来宾第 1325 秒正常关机。证据见 `release-64c95e15-installed-tavern.json`、`release-64c95e15-installed-tavern.txt` 和两种主题的截图。后续 JSON 角色卡传输与新入口需在其对应的发布包中继续验证。

### CHARX 大文件与角色卡权限

从同一已安装的 Ubuntu 26.04 amd64 底盘离线升级至 Whale Deck `032f68ec`，数据库平台保持 `5b7ffaf3`。归档 SHA-256 为 `a07dd10b5d3a0b20ead0fe98cf470800b9c1e7e331fd0c0a2b38182a144ee150`，独立校验 732 个文件。来宾核对了 11 个容器和宿主 Agent 的就绪状态。

真实 Authentik 用户从角色页上传约 13 MiB 的 CHARX，改名并下载，四个附加文件的 SHA-256 逐一一致。缺失附件的替换被拒绝，角色版本保持为 2。只有使用权限的用户可编辑自己的角色，下载角色卡返回 403；有传输权限的用户访问对方角色卡返回 404。组外用户返回 403。撤销使用组成员身份后，原登录会话立即被拒绝，页面清除此前显示的角色。

浏览器已完成断言并写入回执，测试代理在收尾时出现连接重置。独立关机命令完成后，串口记录了正常关机。回执和截图位于本地验收目录，文件名以 `release-032f68ec-installed-charx` 开头。社区来源另按各自提交记录。

### 角色社区来源导入

Whale Deck `5b581470` 和数据库平台 `5b7ffaf3` 的归档独立校验 732 个文件。Ubuntu 26.04 amd64 来宾完成离线升级，核对 11 个容器和宿主 Agent，真实 Authentik 账号登录后进入角色页。首条 Chub 下载在来宾中返回暂不可用，社区来源的安装态浏览器验收未通过。来宾正常关机，初次结果记录为 `release-5b581470-installed-community-first-attempt`。

宿主的受限代理独立连接该公开来源的 IP 时收到 `200 Connection established`。从已安装磁盘启动的独立诊断来宾到达 Linux 登录，但未在限时内到达应用与转发探测步骤。后续在停用应用服务的诊断来宾内，通过同一个受限转发收到 CONNECT 200 和 Chub 下载 HTTP 200，并正常关机。其他来源的原生产品实测和 AI Character Cards 上游限流记录见[酒馆逐项验收](../AI_TAVERN_ACCEPTANCE.md)。

修正诊断用控制面服务的单元名称后，已安装磁盘恢复的独立来宾核对 11 个容器和宿主 Agent，来宾及已安装 API 容器分别通过受限代理得到 Chub 下载 HTTP 200。该次浏览器登录在 Authentik 密码流程下一跳收到 503，下载导入操作尚未执行。来宾正常关机，保留连续的串口和浏览器回执。

`4504e17f` 与数据库平台 `5b7ffaf3` 的归档独立校验 732 个文件。新来宾完成离线升级，11 个容器和宿主 Agent 就绪。真实 Authentik 所有者通过浏览器保存、重开和复制角色卡资料，JSON 导出保留创作者、版本、原始备注及内嵌标签。

浏览器随后从 Chub、RisuRealm、Pygmalion、AI Character Cards 和 Perchance 导入公开角色并重新导出。校验了导出的名称和图像尺寸，Perchance 样例的导出图像为 1×1。仅获酒馆使用权限的账号可编辑自己的角色，无法传输角色卡；另一账号无法导出该角色。组外账号被拒绝，撤销 Authentik 组授权后原会话被拒绝，页面清除已加载角色。来宾正常关机，回执以 `release-4504e17f-installed-tavern` 开头。

### 创作者备注格式预览

`b963cf47` 与数据库平台 `5b7ffaf3` 的离线包独立校验 732 个文件。无桌面 KVM 来宾升级后，真实 Authentik 账号保存和重新打开角色卡。浏览器核对原始备注仍在编辑框内，按需预览显示加粗和斜体，复制与 JSON 导出保留资料。

Chub、RisuRealm、Pygmalion 和 Perchance 再次成功导入并导出。AI Character Cards 此轮返回 HTTP 429，页面显示限流提示，确认没有保存残缺角色。三个账号的角色隔离、组外拒绝及撤权均复验。来宾正常关机，回执以 `release-b963cf47-installed-tavern-notes` 开头。

### 私有角色库分类

`69f1f183` 与数据库平台 `5b7ffaf3` 的离线归档独立校验 732 个文件。无桌面来宾升级后，11 个容器和 Host Agent 就绪。真实 Authentik 账号在浏览器保存私有标签和收藏，按名称搜索及降序排列，再叠加仅收藏及排除标签。确认未提交的角色正文仍在编辑器内，角色库标签保持私有，JSON 角色卡携带原有内嵌标签。

五个社区来源均完成导入及重新导出。Chub 首次返回 HTTP 502，重试后成功。真实 Authentik 账号复验私有角色隔离、传输授权、组外拒绝及撤权。来宾正常关机，回执以 `release-69f1f183-installed-tavern-library` 开头。

`bccf9bdd` 和 `4c91c630` 的首轮虚拟机验收在安装业务组件前退出。两份串口记录均报告验收 ISO 缺少 `run-identity.sh`。修订验收介质的身份准备及证明文件清单已与通过的 `69f1f183` 介质比对，并增加组装前检查。两次失败均保留，原提交继续使用各自的归档及新来宾复验。

`bccf9bdd` 使用同一离线归档在新的无桌面来宾复验通过，安装器核对 732 个文件。真实 Authentik 浏览器验证批量收藏和分类、重命名及移除标签、取消删除、草稿保留，以及独立账号隔离、传输权限及登录后撤权。来宾正常关机。回执保留在 `deploy/artifacts/install-authentik-permission.SvxAoHuk/release-bccf9bdd-installed-tavern-bulk.json`。

`673b5cf8` 与数据库平台 `5b7ffaf3` 的离线归档独立校验 732 个文件。无桌面来宾完成离线升级，真实 Authentik 登录、角色资料、列表筛选和原有批量分类通过。布局用例重新点击仍处于打开状态的「管理标签」按钮，关闭了被测面板，等待输入框超时。来宾随后正常关机。已将排队脚本改为按 `aria-expanded` 确保面板打开。生产构建 Chromium 验证了面板关闭及已打开的两种起始状态，同归档来宾复验已排队。首轮记录保留在 `deploy/artifacts/install-authentik-permission.SvxAoHuk/failed-673b5cf8-tavern-layout-panel.log`，原有批量分类的回执为 `release-673b5cf8-installed-legacy-bulk.json`。布局和本次新增的跨页标签动作继续等待通过回执。

`ce32ba66` 的角色卡 token 统计通过 24 项原生集成测试、16 项生产构建浏览器场景。隔离的 PostgreSQL 容器执行迁移和回退，保留已有角色编号、版本和文本，并校验计数列约束。对应离线发布包通过独立安装器 732 项文件校验，断网运行发布包 API 镜像核对两种词表和许可文件可读。真实 Authentik 来宾实装复验已排队。

`66ae2d8e` 的单角色聊天档案通过 24 项酒馆集成测试。真实 PostgreSQL 和 HTTP 验证会话所有权、并发写入及重试、消息顺序与批量删除、删除原角色后读取旧档案。迁移和回退在隔离 PostgreSQL 容器验证原角色数据仍可读取。生产构建 Chromium 验证移动端与未授权直链。同提交的离线发布包及真实 Authentik 来宾复验继续进行。

### 私有角色头像上传

Whale Deck `6b8a2716` 的归档独立校验 732 个文件。在无桌面 Ubuntu 26.04 来宾离线升级后，11 个容器及 Host Agent 就绪。真实 Authentik 用户从角色页上传约 1.37 MiB 的 PNG，经过宿主维护入口与网关后成功显示 800×600 的头像。读取应答携带 `no-store`，保留验证后的图像数据，未保存的角色描述仍在编辑框中。

损坏图片返回 HTTP 400，页面显示了通用错误，首次浏览器验收在专用提示断言处停止。来宾正常关机。首轮回执以 `release-6b8a2716-installed-avatar-first-attempt` 开头。保持浏览器断言，补齐专用错误码后复验。

修复提交 `f96f8d15` 的发布包再次独立校验 732 个文件。无桌面来宾通过离线升级，11 个容器及宿主 Agent 就绪。三个真实 Authentik 测试账号完成登录，浏览器验证网关传输、800×600 头像显示、损坏文件的专用提示和原版本保留，以及改名、独立复制和移除。拥有酒馆使用权限的账号可以管理自己的头像，跨用户头像读取返回 404，角色卡导出仍走传输授权。撤销组成员身份后，原会话头像返回 403，页面同步清除。来宾正常关机，回执和明暗截图以 `release-f96f8d15-installed-avatar` 开头。

## 尚待核验

- 包含开发运行时 OCI 镜像的发布包在实际存储布局上完成导入、重跑及工作空间使用。
- 以同源发布包在物理工作站验收安装、升级以及重启后的状态。
- 在物理工作站复验手动恢复和数据保留。

无网卡启动、磁盘 UUID、Ubuntu 镜像签名、初次 APT 失败和原生镜像摘要记录位于 `deploy/artifacts/install-headless-qa.mlLVzOIE`。同包续装记录位于本地 `deploy/artifacts/install-headless-readiness.*`。安装入口见 [安装指南](../../deploy/install/README.md#prebuilt-release-archives)。
