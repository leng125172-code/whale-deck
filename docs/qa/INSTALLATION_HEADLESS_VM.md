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

## 尚待核验

- 相同 SHA-256 的完整包在两台干净来宾分别完成首次安装。
- 实际运行的 Agent、MaintenanceHost、网关、API、Worker 和数据库平台就绪，数据库迁移、HTTP 探测和组件来源一致。
- 使用同一发布包重复安装，重启后从实际运行态复核服务和存储。

无网卡启动、磁盘 UUID、Ubuntu 镜像签名、初次 APT 失败和原生镜像摘要记录位于 `deploy/artifacts/install-headless-qa.mlLVzOIE`。安装入口见 [安装指南](../../deploy/install/README.md#prebuilt-release-archives)。
