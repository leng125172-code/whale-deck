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
docker build --build-context "purchase-wheels=$wheel_dir" \
  --tag purchase-list-generator:local "$source_dir"
image_id=$(docker image inspect --format '{{.Id}}' purchase-list-generator:local)
image="purchase-list-generator:local-${image_id:7:12}"
docker tag "$image_id" "$image"
```

在 Whale Deck 仓库根目录运行以上命令。依赖锁适用于工作站的 Linux x86-64 和 Python 3.12。构建阶段离线安装并再次校验 wheel 哈希。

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

由工作站操作员在同一个 shell 使用已授权的 sudo。确认没有同名安装、测试容器已退出，再关闭旧服务。准备和校验最终快照期间，等候浏览器刷新和编辑。

```bash
set -e
install_dir=/data/WhaleDeck/apps/purchase-list-generator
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
