# 为什么首页只看到 6 个应用？

首页只推荐前 6 个镜像。打开「应用管理 → 热门目录」可以翻页，每页最多 12 项。采购单和网站示例排在榜单前面。要找某个镜像，可以输入名称或仓库名，也可以同时筛选来源、分类和版本。

## 怎么安装指定版本？

目录筛选只看卡片上的版本或标签。要选择具体镜像，点「安装」，在「OCI 镜像」下方选来源。

- 「本机标签」只读本机 Docker 镜像。Agent 当前每个镜像 ID 最多返回 20 个标签。如果知道完整名称，也可以手动填写。
- 「查询 Docker Hub」会把当前目录中的公开仓库名和输入的标签关键词发给 [Docker Hub](https://docs.docker.com/reference/api/hub/latest/)。每次取 20 条，面板只显示带 Linux amd64 镜像的有效标签。某一页没有匹配项时，仍可翻到下一页。

点标签会改写镜像名称，例如 `library/nginx:alpine`。切换版本后要重新分析镜像。旧镜像自动填入的环境变量会清空，改过的内容会保留，请检查是否仍适用。点击「预检并安装」，在确认窗口里核对镜像名。

标签可能指向新镜像，`latest` 也不能当作已安装的版本号。采购单生成器和三个网站示例使用随包镜像，不提供标签选择。

### Nginx 为什么要单独配目录？

实测官方 Nginx Alpine 镜像按默认方式启动时会尝试更改缓存目录的所有者。容器没有这项权限，启动反复失败。现在从目录安装官方 Nginx 时，主进程和工作进程都使用用户 101。容器根目录只读，缓存放在 32 MiB 的临时目录，运行文件放在 1 MiB 的临时目录。重启后两处都会清空。

只想从本机访问，可以填写端口映射 `127.0.0.1:8088:80/tcp`，前提是 8088 端口空闲。要换成其他仓库的镜像，请用「自定义安装」。

## 断网时能看到什么？

打开页面时，面板从本机数据库读榜单。Worker 每小时更新一次，如果获取失败，5 分钟后再试。页面上的刷新按钮只重读本机数据。

- 以前取过榜单时，页面显示上次保存的结果和同步时间。旧版只存了 6 项，等下次更新成功就能看到完整榜单。
- 从未取过榜单时，页面列出内置推荐。安装这些推荐仍需本机已有镜像或能联网下载。
- 随包应用单独检查镜像。缺少镜像时可以看到原因，不能点安装。

## 2026 年 12 月 16 日的测试

在临时 PostgreSQL 18 实例上执行迁移。初次读取没有访问外网。写入一份旧格式记录后，Worker 从[轩辕热门榜](https://xuanyuan.cloud/popular)下载了一次，得到 20 个不同的镜像。有效期内再次刷新没有发出请求。测试把时钟拨快两小时，模拟下载失败，核对了上次的 20 项及原同步时间。这里模拟了网络异常，未在断网主机上运行新版 Worker。

浏览器用固定数据测了桌面和手机上的翻页、筛选、清空条件、刷新后页数减少，以及榜单过期和从未同步两种提示。首次测试发现分页组件没有加载，补上组件导入后重测了 1440、390 和 320 像素宽的页面。

第一次查询 Docker Hub 没拿到结果，原因未确认。再次查询 `alpine` 时拿到 20 条匹配记录。通过 Agent 读取本机标签后，选用本地 `library/nginx:alpine` 实际安装并访问默认首页，核对了安装记录和镜像 ID。Docker Hub 的结果仅说明有对应平台的镜像，实际安装只测了下面这个版本。

## 复测

在仓库根目录运行以下命令。联网测试需要普通用户能使用本机 Docker，且本机已有脚本指定摘要的 PostgreSQL 镜像。脚本不会拉取镜像或发布数据库端口，结束时移除临时容器。

```bash
dotnet test tests/WhaleDeck.IntegrationTests -c Release --filter 'FullyQualifiedName~WhaleDeck.IntegrationTests.Catalog.'
python3 -B deploy/validation/validate_catalog_native.py --live
cd web
pnpm exec playwright test e2e/application-catalog.spec.ts e2e/application-tags.spec.ts
```

要复测 Nginx，在仓库根目录执行以下命令。测试依赖榜单仍含 `library/nginx`，本机 `nginx:alpine` 的镜像 ID 必须为 `sha256:df221db836e1754089190208cee7eeda94f233197056426eda74a43ab1abeac2`。测试使用随机的本机端口，结束时卸载测试应用。

```bash
python3 -B deploy/validation/validate_catalog_native.py --live --test-nginx
```
