# WhaleDeck

WhaleDeck 是运行在单台 Linux 主机上的管理面板，用来部署应用、管理容器和文件，并提供数据库、备份、开发空间和网站等功能。每台符合支持要求的主机都可以独立安装，不需要 Precision 7920 硬件，也不需要连接开发机。采购单生成器随发布包提供。

项目仍在开发，`dev` 用于持续集成，`master` 用于正式发布。当前不能把 `dev` 当作已经完成全部验收的稳定版。

## 当前进度

截至 2026-12-15，`94971aec` 完整包已通过在线和无网卡离线安装、重复执行、重启，以及真实登录后的以下业务测试。数据库版本为 `06041db0`，测试配置为无桌面 Ubuntu 26.04 amd64、8 vCPU、16 GiB 内存、160 GiB 普通系统盘。

- 网站上传、发布、停用和删除草稿。
- 证书导入、自签名、替换、重启后读取和删除。
- HTTPS 证书与监听配置、首次发布、换证书后重新发布、重启访问和停用；原 HTTP 网站同时可用。
- 采购单安装、更新重装、启动失败后的手动修复；重启后读取数据和导出 Excel。

两种模式分别完成了整轮独立检查，安装母盘保持原样。测试条件与原失败记录见[候选安装包](docs/qa/WEBSITE_TLS_RELEASE.md)和[安装后的页面业务](docs/qa/WEBSITE_TLS_INSTALLED_BUSINESS.md)。

完整目标有 59 项主任务：49 项部分实现，8 项待实现，2 项待最终验收。每项包含多个子功能，目前没有整项满足全部验收要求；不能把 49/59 当作总完成率。酒馆的 272 个 ST 条目、6 个 PET 类别及 16 个供应商/Live2D 子项也须分别验收。

证书详情新增了本机信任和吊销缓存检查，API、页面及数据库测试通过，新版尚未实装。已支持手动联网检查完整吊销列表。公网签发机构实测、ACME、续期和到期提醒仍待完成。其他系统和架构、最低资源、持续负载、实体工作站及最终 `master` 也未验收。各阶段状态见[开发进度](docs/PROGRESS_ESTIMATE.md)，完整要求见[P0–P5 目标第 1 节](docs/GOAL_P0_P5.md)，功能文档见[文档索引](docs/README.md)，保留和移出的功能见[项目范围](docs/SCOPE_SINGLE_WORKSTATION.md)。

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
