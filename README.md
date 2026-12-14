# WhaleDeck

WhaleDeck 是运行在单台 Linux 主机上的管理面板，用来部署应用、管理容器和文件，并提供数据库、备份、开发空间和网站等功能。每台符合支持要求的主机都可以独立安装，不需要 Precision 7920 硬件，也不需要连接开发机。采购单生成器随发布包提供。

项目仍在开发，`dev` 用于持续集成，`master` 用于正式发布。当前不能把 `dev` 当作已经完成全部验收的稳定版。

## 当前进度

截至 2026-12-14，已完成的安装测试如下。系统均为 Ubuntu 26.04 amd64，使用普通 160 GiB 系统盘。

| 功能版本   | 配置           | 在线安装、重复执行、重启 | 无网卡离线安装、重复执行、重启 | 页面操作                                 |
| ---------- | -------------- | ------------------------ | ------------------------------ | ---------------------------------------- |
| `c6f26978` | 8 vCPU、16 GiB | 通过                     | 通过                           | 证书、网站与采购单在线、无网卡离线均通过 |
| `298836b0` | 8 vCPU、16 GiB | 通过                     | 通过                           | 网站与采购单在线、离线均通过             |
| `298836b0` | 4 vCPU、16 GiB | 通过                     | 通过                           | 离线通过；在线业务待测                   |

安装后已测试网站上传、发布、停用和删除草稿，以及采购单安装、更新重装、启动失败后的手动修复。重启后，网站可访问，采购单数据和 Excel 导出正常。证书管理支持 PEM 导入、自签名、加密保存、查看、替换和删除，在线与离线副本均已实际操作。

网站 HTTPS 发布仍在开发，页面暂时不能配置。后台已能固定证书版本，并保存发布计划和加密证书包。私钥传递、Agent 缓存、过期包回收和存储满额处理已通过组件测试。

证书传递服务与私有 RPC 已通过实际测试，发布组件的实际 HTTPS 检查、换证书及失败恢复也已通过测试。后台 TLS 发布任务和页面尚未接完。这些改动还没有打入安装包，证书信任、吊销及自动续期也待开发。详情见[证书管理](docs/qa/WEBSITE_CERTIFICATE_MATERIAL.md)和[HTTPS 发布计划](docs/qa/WEBSITE_TLS_PUBLICATION_PLANS.md)。

上表只说明列出的配置和功能已测过，最低配置、持续负载、其他系统或架构、实体机验收仍未完成。测试条件和原失败记录见[网站与采购单测试](docs/qa/WEBSITE_MANAGED_ANCESTOR_ACCESS.md)。

59 项主任务的状态如下。每项包含多个子功能，不能按“有代码”折算总完成率。

| 状态                             | 项数 |
| -------------------------------- | ---: |
| 部分实现，仍有子功能或测试未完成 |   49 |
| 待实现                           |    8 |
| 待验收                           |    2 |
| 全部子功能验收完成               |    0 |

完整目标包括 59 项主任务，以及酒馆、供应商和 Live2D 的子项。已有功能分别记录实现和测试情况，尚未完成整套验收。需求以 [P0–P5 目标第 1 节](docs/GOAL_P0_P5.md)为准，其他功能文档见[文档索引](docs/README.md)。旧版[实施记录](docs/IMPLEMENTATION_STATUS.md)保留了历次操作，不代表最新版本已全部通过。

各阶段计数和安装测试范围见[开发进度](docs/PROGRESS_ESTIMATE.md)。保留和移出的功能见[项目范围](docs/SCOPE_SINGLE_WORKSTATION.md)。

## 安装

正式交付提供在线和离线两种入口，两者使用同一个发布包和 SHA-256。安装前应先核对发布包支持的系统、版本和架构，以及所需资源。当前的完整依赖包含要求 amd64 和 AVX 的数据库镜像，不能据此宣称支持所有 Linux 或 ARM 主机。

下面是发布包的安装方式；地址、文件名、校验值和访问地址需要替换为该版本提供的值：

```bash
sudo bash whaledeck-install.sh --online "$release_url" \
  --release-sha256 "$release_checksum" --host "$panel_host"
sudo bash whaledeck-install.sh --offline /path/to/whaledeck-release.tar \
  --release-sha256 "$release_checksum" --host "$panel_host"
```

安装器会检查主机、校验发布包、载入镜像、安装宿主服务并启动应用。访问地址和存储位置可以配置；已有实例保留登记的路径和私有配置，变更路径需要单独迁移。单盘安装可以保留历史版本，独立备份仍需另外的存储。

开发者可先预览源码安装流程，不会联网或修改系统：

```bash
bash install.sh --dry-run
bash install.sh --dry-run --dependencies-only
```

详细参数、前置要求、安装中断后的处理及已测试配置见[安装指南](deploy/install/README.md)和[主机安装测试](docs/PORTABLE_HOST_INSTALLATION.md)。其他系统版本、架构及实体机尚未完成整套测试。

## 登录与访问

用户登录由 Authentik 处理，WhaleDeck 不另外保存人类用户密码或复制用户资料。首次安装会生成管理员初始凭据，安装器只显示私有文件的位置；已有账号不会被重置。

默认入口：

- 面板：`http://<主机可达地址>:8080`
- Authentik：`http://<主机可达地址>:8081`

正常登录使用 Authentik 根地址。`/setup` 仅用于首次设置。合法域名和 HTTPS 可以另行配置，不要求修改所有客户端的 hosts 文件。

宿主 MaintenanceHost 提供对外入口，网关上游只监听回环地址 `18080/18081`。API、Worker、数据库、缓存和 Authentik 容器不直接发布主机端口；API 和 Worker 通过 Agent 的 Unix Socket 执行获准操作，不挂载 Docker Socket。

## 开发

后端使用 .NET 10、ASP.NET Core、EF Core 和 PostgreSQL；缓存使用 Valkey。前端使用 Vue 3、TypeScript、Vite、Pinia 和 Element Plus，由 Nginx 提供页面和反向代理。

代码目录：

```text
src/
  WhaleDeck.Domain/           领域模型
  WhaleDeck.Application/      用例和接口
  WhaleDeck.Infrastructure/   数据库与外部服务
  WhaleDeck.Api/              HTTP、BFF 与 OIDC
  WhaleDeck.Worker/           后台任务
  WhaleDeck.Agent/            宿主操作
  WhaleDeck.MaintenanceHost/  独立维护入口
  WhaleDeck.Migrator/         数据库迁移
  WhaleDeck.Contracts/        通信契约
web/                         管理页面
tests/                       后端测试
deploy/                      安装、镜像和验证工具
```

在 `dev` 或功能分支开发，通过测试和实际部署验证后，再将正式版本合入 `master`。不要直接在 `master` 提交功能改动。

```bash
dotnet restore
dotnet build --configuration Release --no-restore
dotnet test --configuration Release --no-build

cd web
corepack pnpm install --frozen-lockfile
corepack pnpm lint
corepack pnpm test:unit
corepack pnpm build
```

若 Node/Corepack 不接受环境中的 SOCKS 代理地址，为当前命令提供 HTTP 代理或临时清除相关变量即可，不要修改系统代理。

本地配置从 `.env.example` 复制到 `.env`，Linux 权限设为 `0600`，并替换占位值。正式构建从 `.images.env.example` 准备固定镜像摘要；凭据和私有配置均不能提交到 Git。数据库结构变更使用 EF Core migration。

容器日志使用 Docker `local` 驱动，每个容器最多保留 5 份压缩的 10 MiB 日志。请求日志默认不逐条打印，以免长期运行时占满磁盘。
