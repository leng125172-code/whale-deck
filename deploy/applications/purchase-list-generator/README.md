# 采购单生成器

采购单生成器作为 Whale Deck 独立托管应用运行，Compose 项目名为 `whaledeck-app-purchase-list-generator`。本机浏览器沿用 `http://127.0.0.1:18766`，采购业务仍使用原 SQLite、模板版本和 Excel 导出格式。当前应用沿用本机访问模型，部署只发布 IPv4 回环端口。

镜像从本机的采购单生成器源码构建。构建上下文使用白名单，生产 SQLite、备份和两份业务工作簿保存在独立数据目录。镜像与数据均留在工作站。镜像引用固定在构建所得的本机标签，应用自动更新关闭。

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
