# 采购单生成器

采购单生成器作为 Whale Deck 独立托管应用运行，Compose 项目名为 `whaledeck-app-purchase-list-generator`。本机浏览器沿用 `http://127.0.0.1:18766`，采购业务仍使用原 SQLite、模板版本和 Excel 导出格式。当前应用沿用本机访问模型，部署只发布 IPv4 回环端口。

镜像从本机的采购单生成器源码构建。构建上下文使用白名单，生产 SQLite、备份和两份业务工作簿保存在独立数据目录。镜像与数据均留在工作站。部署引用固定为完整本机镜像 ID（`sha256:` 加 64 位），应用自动更新关闭；便于查找的本机标签不作为最终部署身份。

## 构建及验证候选

```bash
source_dir="$HOME/GitRepos/采购单生成器"
recipe_dir="$PWD/deploy/applications/purchase-list-generator"
wheel_dir=$(mktemp -d)
"$source_dir/.venv/bin/python" -m pip download --index-url https://pypi.org/simple \
  --only-binary=:all: --require-hashes \
  -r "$source_dir/requirements.container.txt" --dest "$wheel_dir"
docker build --provenance=false --build-context "purchase-wheels=$wheel_dir" \
  --tag purchase-list-generator:local "$source_dir"
image_id=$(docker image inspect --format '{{.Id}}' purchase-list-generator:local)
image="purchase-list-generator:local-${image_id:7:12}"
docker tag "$image_id" "$image"
```

在 Whale Deck 仓库根目录运行以上命令。依赖锁适用于工作站的 Linux x86-64 和 Python 3.12。构建阶段离线安装并再次校验 wheel 哈希。

镜像预建 UID/GID `1000:1000`、权限 `0750` 的空数据目录及报表子目录，使默认非 root 入口可以初始化空实例。打包探针同时核对这两个目录和实际运行身份；不满足时拒绝打包。仅填写镜像和端口的自定义安装将数据写入容器可写层，不能用作持久数据部署；正式采购单安装继续使用下述显式数据挂载和一致快照流程，不通过匿名卷隐藏数据位置。

以原服务用户运行 `prepare.py`，它会经 SQLite 在线备份接口读取一致快照，校验数据库完整性，并复制两个由原应用提供下载的工作簿。目标必须是新目录。测试使用单独端口和单独快照，正式切换时重新取快照。

`--image`接受上述带构建 ID 的标签或完整本机镜像 ID。准备程序只查询本机 Docker，不拉取镜像；标签必须仍指向其名称对应的构建，再将解析出的完整镜像 ID 写入`.env`和`manifest.json`，原输入仅作来源记录。后续标签变化不改变该安装目录选择的镜像内容。镜像被清理或无法核实时明确失败，不自动替换版本。镜像 ID 表示本机内容身份，不等同于仓库的 manifest 摘要；`pull_policy: never`保持。

```bash
stage_root=$(mktemp -d)
python3 "$recipe_dir/prepare.py" "$source_dir" "$stage_root/qa" --image "$image" --port 18767
docker compose --project-directory "$stage_root/qa" up -d --wait --wait-timeout 75
curl --fail --noproxy '*' http://127.0.0.1:18767/healthz
docker compose --project-directory "$stage_root/qa" down
```

同时确认安装名没有被其他 Compose 项目使用。QA 配置使用正式项目名，以便用相同的 Compose 安全规则验证。若正式实例已经运行，使用独立工作站或先另选 QA 项目名。

## 正式切换

由目标主机操作员在同一个 shell 使用已授权的 sudo。应用目录从该实例的固定 Root 登记读取，不能把开发工作站的路径直接套到新机。确认没有同名安装、测试容器已退出，再关闭旧服务。准备和校验最终快照期间，等候浏览器刷新和编辑。

```bash
set -e
registered_root=$(sudo -n /usr/bin/python3 -B -I /usr/local/libexec/whaledeck-managed-paths.py environment)
IFS=$'\t' read -r registered_key managed_root <<< "$registered_root"
[[ $registered_key == WHALEDECK_MANAGED_DATA_ROOT && -n $managed_root ]]
install_dir="$managed_root/apps/purchase-list-generator"
sudo -n test ! -e "$install_dir"
sudo -n test ! -L "$install_dir"
sudo -n -v
systemctl --user stop purchase-list-generator.service
python3 "$recipe_dir/prepare.py" "$source_dir" "$stage_root/production" --image "$image"
sudo -n install -d -m 0750 -o whaledeck-agent -g whaledeck "$install_dir"
sudo -n install -m 0600 -o whaledeck-agent -g whaledeck \
  -t "$install_dir" "$stage_root/production/compose.yml" \
  "$stage_root/production/.env" "$stage_root/production/manifest.json"
sudo -n cp -a --no-clobber "$stage_root/production/data" "$install_dir/data"
sudo -n docker compose --project-directory "$install_dir" up -d --wait --wait-timeout 75
curl --fail --noproxy '*' http://127.0.0.1:18766/healthz
```

在 Whale Deck 管理员的 Compose 项目页确认 `application:purchase-list-generator` 为健康，并核验原历史清单、BOM 和 Excel 下载后，再执行 `systemctl --user disable purchase-list-generator.service`，避免下次登录时争抢端口。旧 SQLite 文件保留，用于迁移校验。容器开始接受新写入后，回切前先停容器并备份其最新 SQLite，再按该备份恢复原服务。

如果正式容器在交给用户前启动失败，用 `sudo -n docker compose --project-directory "$install_dir" stop` 停止已经创建的容器，再运行 `systemctl --user start purchase-list-generator.service` 恢复原入口。保留候选目录和日志用于定位失败。

## 2026-12-07 工作站验收

固定 Python 基础镜像和校验过的四个 wheel 完成实际构建。本机镜像为 `purchase-list-generator:local-221d69131819`。镜像内未发现生产 SQLite 或工作簿。原应用 29 项 Python 测试及 4 个前端脚本通过。

以原 SQLite 的在线备份实际启动 Compose，容器健康检查通过，进程 UID/GID 为 1000，根文件系统只读，端口只发布到 `127.0.0.1:18767`。启动前后数据库逻辑摘要相同。首页、BOM、历史清单、数据库结构图、历史 XLSX 导出和两份现有 XLSX 下载通过验证。错误的 Host 或写入 Origin 返回 403。写入一张测试清单后重新创建容器，能读取该清单并导出 XLSX。测试容器和网络已清理。

以 `7161ec91` 的 Whale Deck Agent 在同一工作站使用独立注册目录、SQLite 快照和真实 Docker 复验。Compose 项目预检、启动、重启、重新部署和停止通过。重启保留容器，重新部署替换容器，重建后的 HTTP 健康检查通过，停止后 SQLite 挂载仍在。验收结束后已清理测试容器、网络和 SQLite 副本，旧服务入口重新核对为 HTTP 200。

私有证据包 `deploy/artifacts/purchase-list-generator-managed-lifecycle-7161ec91a37384c3186bffa6d44c2650783ca2fa/` 含 5 个文件，清单 SHA-256 为 `03f21ffec7a4d61cba7feb5b04926291ef20801a76562ba4b5dee6927707af2e`，逐文件复验通过。

正式实例尚待写入托管应用目录，并以已安装的 Whale Deck 网页验收项目发现和业务。当前会话的 `NoNewPrivs=1` 阻止用 sudo 写入该目录。原 systemd 服务继续在 `127.0.0.1:18766` 提供业务服务。

## 2026-12-10 完整本机镜像身份

配方原先将带12位构建标识的标签直接写入Compose环境与manifest；标签仍可被重新指向其他内容。现在准备时解析并核对完整本机镜像ID，最终部署配置只保存完整ID，原输入单独记录。镜像不存在、标签已不匹配、检查超时和异常输出均在写入目标前拒绝。仍不拉取镜像、不改原数据库、不覆盖既有目标，不扩大容器权限或端口。

8项专项及包含它们的67项平台回归通过，启用ResourceWarning错误检查。专项首轮夹具的SQLite连接未关闭提示已修正，不改变产品备份逻辑。真实Docker复验以既有采购镜像为只读父镜像创建两份专属测试镜像：准备A、把专属标签改指B、通过真实Compose解析后创建并运行容器，实际仍为A；重新使用已改指的构建标签准备会拒绝，目标未创建，合成输入摘要保持，父镜像保持，测试容器和镜像已清理。

首次原生验证的功能断言通过，但清理尝试再次删除随最后标签移除而已消失的镜像，整轮退出1。原回执与失败日志保留，残余专属镜像按准确ID清理；验证器改为查询实际剩余镜像，并仅在功能与清理均完成后记录passed。修正后整轮退出0，源码摘要独立复核一致。

以上只签镜像身份及准备行为，不是采购业务或正式工作站托管验收。复验使用隔离Docker资源及合成SQLite/复制标记，没有读取生产采购数据，也没有启动同名Compose项目。现有原生入口首页实际返回200，健康路径healthz返回404；本轮没有切换或重启该进程，不能把原生首页响应当作新容器健康。正式托管、Whale Deck网页验收及采购镜像的完整离线交付继续。

离线检查命令：

```bash
python3 -W error::ResourceWarning -m unittest discover -s tests -p test_platform_purchase_image_identity.py
```

独立Docker身份复验使用`deploy/validation/verify_purchase_image_identity.py`，要求普通用户、准确的既有本机镜像ID和一个全新的私有输出目录。它不验证采购页面、SQLite业务模型或Excel导出，不替代前述业务验收。

## 同版在线与离线发布载荷

`package.py`为核心发布准备固定的七文件采购载荷：原生架构镜像、对应运行源码档案、源码/镜像元数据、Compose配方、准备程序、说明和第三方许可。它只接受已存在的完整本机镜像ID，不拉取镜像。运行源码从固定白名单读取，与镜像内实际文件逐字节摘要核对；包括应用自带的参考TSV和前端资源，不包含生产SQLite、备份或两份历史业务工作簿。四个Python依赖必须同时符合哈希锁与镜像内实际版本。Vue、Element Plus及四个Python包许可随载荷保留，不将此检查当作基础系统全部许可审计。

在Whale Deck仓库根目录准备一个全新输出目录，再交给核心发布器：

```bash
purchase_image=$(git -C "$whaledeck_checkout" show "$whaledeck_revision:src/WhaleDeck.Contracts/Applications/purchase-list-generator.json" | jq -er '.image')
python3 -B deploy/runtime-images/site-examples/build.py /path/to/core-staging/images/site-examples
python3 deploy/applications/purchase-list-generator/package.py \
  --source "$HOME/GitRepos/采购单生成器" \
  --image "$purchase_image" \
  --output /path/to/new-purchase-payload
python3 deploy/install/verify-release.py create /path/to/core-staging /path/to/new-release.tar \
  --distribution ubuntu --version 26.04 --architecture amd64 \
  --source "$whaledeck_revision" --database "$database_revision" \
  --source-repository "$whaledeck_checkout" --database-repository "$database_checkout" \
  --purchase-payload /path/to/new-purchase-payload
```

两个revision必须为本次实际构建的完整提交SHA。发布器从各自固定目录读取文件，拒绝不完整载荷、多余文件、符号链接、异常嵌套源码档案及源码/配方摘要不一致，不向输入目录合并或写入。采购载荷目前只支持Linux amd64；旧版不含采购载荷的核心包继续可验证，但不能作为最终采购离线交付。

可移动安装脚本的在线下载与离线本地包使用同一个校验及导入过程，加载采购镜像后复核完整原生镜像ID和架构，不自动启动采购实例或切换原服务。对应源码和配方保存在同一发布档案中；镜像可用并不代表已完成托管目录、数据迁移或Whale Deck网页验收。

实际本机探针核对30个源码文件、29个镜像运行文件及四个依赖；探针禁网、只读、普通UID、移除全部capability、限制内存与进程数，不启动采购服务。首次导出发现原构建ID为OCI索引，限定平台的保存/加载产生另一原生manifest身份，严格导入检查因此拒绝。失败记录保留；修正为导出前解析并固定linux/amd64的完整身份`sha256:94aa41dcfa5e97e403e5f576d2bf22d779c246aea326cca8e543cb48822526ae`，实际重新加载和身份核对通过，未放宽身份校验。运行源码清单SHA256为`50308de335ba16b7eab38fa21f9af2ef77b295af93647139e2cb533d6f29165a`。

9项发布专项、包含它们的76项平台回归、34项安装器回归及安装CLI检查通过。可移动脚本在仓库外验证合成完整载荷通过；实际采购载荷已由本机Docker核对，但本次完整核心发布包与新的在线/无网卡离线实装仍待，不能把合成检查或单独镜像加载算成整包部署通过。

后续c1935e63准确完整包已构建并独立核对739文件、708宿主摘要、六组件及三镜像12份许可，采购七文件确实包含在同一档案。进一步从实际档案执行准备程序和Compose，以随包运行时初建SQLite及合成业务输入验证清单写入、容器确实重建后的完整读回、重建前后XLSX、两份准备工作簿下载、Host/Origin拒绝及SQLite完整性。最终整轮退出0，测试资源清理独立复核；初始化缺tmpfs及SQLite协调文件误判的两次QA失败保留。新干净安装、Whale Deck网页与实体机托管仍待，详见[实际发布业务证据](../../../docs/qa/PURCHASE_RELEASE_BUSINESS.md)。
