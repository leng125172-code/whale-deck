# 在线与离线安装的虚拟机验收

两轮安装均使用同一份 Ubuntu Server 26.04 amd64 基础镜像的独立系统盘。来宾通过 KVM 启动，使用串口记录。每轮都为 `/data` 和 `/dataNvme` 挂载独立 ext4 设备。离线来宾用 `-net none` 启动，安装前确认只有 `lo` 且无默认路由。在线来宾经虚拟网络，从校验过测试 CA 的 HTTPS 端点下载同一个包。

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

## 尚待核验

- 相同 SHA-256 的完整包在两台干净来宾分别完成首次安装。
- 实际运行的 Agent、MaintenanceHost、网关、API、Worker 和数据库平台就绪，数据库迁移、HTTP 探测和组件来源一致。
- 使用同一发布包重复安装，重启后从实际运行态复核服务和存储。

无网卡启动、磁盘 UUID、Ubuntu 镜像签名、初次 APT 失败和原生镜像摘要记录位于 `deploy/artifacts/install-headless-qa.mlLVzOIE`。同包续装记录位于本地 `deploy/artifacts/install-headless-readiness.*`。安装入口见 [安装指南](../../deploy/install/README.md#prebuilt-release-archives)。
