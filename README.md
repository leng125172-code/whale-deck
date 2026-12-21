# WhaleDeck

用 WhaleDeck 可以在一台 Linux 主机上部署应用、管理容器和文件，也可以管理数据库、备份、开发空间和网站。每台主机独立安装，无需连接开发机，也不限于 Precision 7920。安装包自带采购单生成器。

目前是开发版。[安装测试记录](docs/PORTABLE_HOST_INSTALLATION.md#当前测试结果)列出了每个版本在哪些环境跑过，哪些步骤失败了。

## 安装

在线和离线安装用同一个脚本和发布包。当前测试环境是运行 systemd 的 Ubuntu 26.04 amd64，CPU 需支持 AVX。其他系统版本和 ARM 主机尚未通过整套测试。

新版脚本可以在下载完整安装包之前[检查目标主机](docs/PORTABLE_HOST_INSTALLATION.md#下载前检查主机)。用普通账号运行，按输出中的 `releaseTarget` 核对发行版、版本号和架构。旧脚本没有这个字段时，请手动核对。

```bash
bash ./whaledeck-install.sh --check-host
```

如果输出里有 `defaultStorage`，先查看默认存储位置是否够用。运行数据和备份放在同一分区时，至少要留 72 GiB，使用率还得低于 85%。[查看分盘要求和报错说明](docs/PORTABLE_HOST_INSTALLATION.md#检查默认存储位置)。

若要换盘，先用 [`--check-storage` 比较新目录](docs/PORTABLE_HOST_INSTALLATION.md#新装前比较其他目录)。仅适用于列出此选项的脚本。

在安装文件所在目录执行。把 `panel_host` 设为面板使用的主机名或 IP，`release_checksum` 填该版本发布时提供的 SHA-256。新主机可以用以下两种方式之一安装。示例采用已测试的 `compact` 配置。

如果脚本的 `--help` 中列出了 `--release-sha256-file`，可把下面命令中的 `--release-sha256 "$release_checksum"` 换成 `--release-sha256-file ./release.sha256`。两种写法选一种。先从可信的发布记录核对校验值。旧版脚本（包括 `ac648665` 随包脚本）仍用下面的写法。

**离线安装**只需要本地文件。先校验包，成功后再安装。

```bash
bash whaledeck-install.sh --verify-release ./release.tar \
  --release-sha256 "$release_checksum" &&
sudo bash whaledeck-install.sh --offline ./release.tar \
  --release-sha256 "$release_checksum" --resource-profile compact --host "$panel_host"
```

**在线安装**需要把 `release_url` 设为这个包的 HTTPS 地址。

```bash
sudo bash whaledeck-install.sh --online "$release_url" \
  --release-sha256 "$release_checksum" --resource-profile compact --host "$panel_host"
```

需要在这台主机上发布网站时，安装前先看[如何分配网站端口](docs/PORTABLE_HOST_INSTALLATION.md#如何分配网站端口)。已有实例请按[升级与恢复说明](deploy/install/README.md)操作。

安装器会检查主机、校验发布包、载入镜像、安装宿主服务并启动应用。可以指定访问地址和存储位置。已有实例会保留登记的路径和私有配置，变更路径需要单独迁移。单盘安装可以保留历史版本，独立备份仍需另外的存储。

从源码安装时，可以先预览执行步骤。以下命令不会联网或修改系统。

```bash
bash install.sh --dry-run
bash install.sh --dry-run --dependencies-only
```

详细参数、前置要求、安装中断后的处理及已测试配置见[安装指南](deploy/install/README.md)和[主机安装测试](docs/PORTABLE_HOST_INSTALLATION.md)。其他系统版本、架构及实体机尚未完成整套测试。

## 登录与访问

用户登录由 Authentik 处理，WhaleDeck 不另存登录密码，也不复制用户资料。首次安装会生成管理员初始凭据，安装器只显示私有文件的位置；已有账号不会被重置。

默认入口：

- 面板：`http://<主机可达地址>:8080`
- Authentik：`http://<主机可达地址>:8081`

正常登录使用 Authentik 根地址。`/setup` 仅用于首次设置。合法域名和 HTTPS 可以另行配置，不要求修改所有客户端的 hosts 文件。

宿主 MaintenanceHost 提供对外入口，网关上游只监听回环地址 `18080/18081`。API、Worker、数据库、缓存和 Authentik 容器不直接发布主机端口；API 和 Worker 通过 Agent 的 Unix Socket 执行获准操作，不挂载 Docker Socket。

## 哪个版本装过？

[`28914a7f`](docs/PORTABLE_HOST_INSTALLATION.md#28914a7f-安装包) 通过了在线和无网卡离线的首装、重复安装和重启检查。较新的 [`6483fb0b`](docs/PORTABLE_HOST_INSTALLATION.md#6483fb0b-安装包) 通过离线三项检查，在线首装时 SQL Server 两次崩溃。

[`455c9594`](docs/PORTABLE_HOST_INSTALLATION.md#455c9594-安装记录) 在两台无桌面 Ubuntu 26.04 amd64 虚拟机上都通过了首装、重复安装和重启。一台联网，另一台没有虚拟网卡。

两台机器都能发布网站、更换 HTTPS 证书，并从面板安装[三个网站示例](docs/qa/SITE_RUNTIME_EXAMPLES.md)。采购单生成器更新、重装和系统重启后，原清单仍能导出 Excel。

[历次安装记录](docs/PORTABLE_HOST_INSTALLATION.md#当前测试结果)列出了各版结果，包括[重复安装失败](docs/PORTABLE_HOST_INSTALLATION.md#重复安装时主机检查失败)、[查询网站返回 503](docs/qa/WEBSITE_RUNTIME_REFRESH.md)、[示例安装返回 400](docs/qa/SITE_RUNTIME_EXAMPLES.md#为什么点了预检却没出现确认框)和[重启后检查暂停](docs/qa/WEBSITE_AVAILABILITY.md#重启后为什么显示已暂停)。

## 开发版还在改什么？

下载的应用备份可以[直接解包到新目录](docs/qa/APPLICATION_ISOLATED_RESTORE.md#直接恢复下载包)。用普通账号操作，原应用不会被替换。迁移静态网站时，可以[导出路由和公开文件](docs/qa/WEBSITE_ROUTING_COPY.md)，在目标主机重新选择监听地址和证书。数据库需要另行备份。

在 `dev` 上，可以检查本机是否信任证书，查看吊销缓存，也可以手动联网查吊销状态。用 Let’s Encrypt 的两张测试证书查过，结果与 OpenSSL 一致。证书即将到期时，站内消息会列出受影响的网站。

面板已支持[申请证书](docs/qa/WEBSITE_ACME.md#手动申请与域名验证)。保存后可以按需[开启自动续期](docs/qa/WEBSITE_ACME.md#开启自动续期)。续期只更新证书库，网站要重新发布才会使用新版本。签发和续期目前只在隔离环境里测过。安装包 `7116a424` 支持手动申请，暂不含自动续期。

59 项主任务的实现和验收情况见[分阶段进度](docs/PROGRESS_ESTIMATE.md#整体还差多少)。目前没有整项通过全部验收。酒馆另有 272 个 ST 条目、6 个 PET 类别和 16 个供应商及 Live2D 子项要逐项核对。

日常开发和集成用 `dev`。正式发布用的 `master` 还需完成实体工作站、最低资源和持续负载等测试。

[开发进度](docs/PROGRESS_ESTIMATE.md) · [完整目标](docs/GOAL_P0_P5.md) · [功能文档](docs/README.md) · [项目范围](docs/SCOPE_SINGLE_WORKSTATION.md)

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
