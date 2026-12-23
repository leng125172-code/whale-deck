# 镜像清理中断后怎么查

打开任务详情，查看 Docker 已确认删除的镜像 ID。遇到中断，先刷新镜像列表，核对其余镜像，再生成新清单。网络中断或 Agent 意外退出时，最后一次删除可能已经执行，但回执还没写入。

| 错误码 | 含义 |
| --- | --- |
| `IMAGE_CLEANUP_PLAN_REJECTED` | 执行前检查失败。检查 Docker 是否可用、镜像列表是否变化、清单是否已过期。 |
| `IMAGE_CLEANUP_INTERRUPTED` | 清理中断。已确认的删除记录仍可查看。 |
| `IMAGE_CLEANUP_RECEIPT_INVALID` | Agent 返回成功，但 Worker 无法核对记录。任务按失败处理。 |

清理预览会说明为什么保留镜像。一个镜像只计一次，依次检查内置应用、开发环境、保留标记、容器引用、标签和仓库摘要。已停止的容器仍算引用。

即使还没安装采购单生成器，清理也会跳过它的内置镜像。开发环境按镜像 ID 识别 IDE，镜像没有标签、工作区全部关闭时仍会保留。面板也不允许给这些镜像添加标签或推送到仓库。

Docker 的悬空列表有时会省略标签。Agent 用镜像 ID 核对悬空列表和完整列表，只要其中一份显示标签、仓库摘要、保留标记或容器引用，就跳过这个镜像。如果同一份列表里有重复 ID，或者完整列表里找不到候选镜像，Agent 会拒绝生成清单。刷新镜像列表后再试。

清单有 5 分钟有效期。每次删除前，Agent 再查一次容器引用和保留标记。外部工具仍可能在查询和删除之间改动镜像。清理时请避免同时给这些镜像打标签。清单里的容量是上限，共享层可能仍被其他镜像使用。

### 12 月 22 日，主机只读预览

本机 Docker 返回了 12 条悬空记录。逐个查询后发现，其中一个镜像有两个标签，悬空列表却没列出来。核对完整列表后，预览保留了这个镜像、4 个开发环境镜像和 4 个内置应用镜像，剩下 3 个候选。这次没有删除主机镜像。

在 Linux 上设置 `WHALEDECK_TEST_DOCKER_USAGE=1` 并运行 `dotnet test tests/WhaleDeck.UnitTests --filter FullyQualifiedName~ImageCleanup`，可以复测本机预览。测试中的删除请求只发给临时 Unix 套接字上的模拟服务。它会在第一项删除后给第二项加上标签，检查 Agent 是否停止并保留第一项的删除记录。

## 在已安装的虚拟机里验证清理

从已通过安装验收的系统盘创建一次性写入层。使用 KVM 或 QEMU，序列号设为 `wd-cleanup-image-qa`。这项检查会删除一个专门生成的测试镜像，只在隔离的测试机里运行。

1. 在虚拟机里以 root 运行 `python3 -IB deploy/validation/installed_image_cleanup.py --install`。它会记录原有镜像集合的摘要，导入三个不同的镜像，给其中一个加保留标记，用另一个创建不启动的容器。
2. 在验收用的固定命令列表中加入 `cleanup-probe`，只允许执行同一脚本的 `--probe`。检查命令返回测试镜像 ID、原有镜像集合摘要和候选镜像是否存在。
3. 在验收浏览器登录管理员账号，调用 `verifyInstalledImageCleanup({ page, read, expect, guest, lab })`。只有预览清单与页面都仅列出预期的一个测试镜像，且主机状态没有变化时，脚本才会确认清理。
4. 核对任务回执和两条审计记录。原有镜像、带保留标记的镜像和未启动容器的引用都应保持不变。再次预览应显示空清单，不再提供确认按钮。脚本通过后写入 `installed-image-cleanup.json`。

### 12 月 22 日的清理复测

在 `571c79aa` 的安装环境中，首次提交后查询任务详情收到 503。遇到这种情况，先从任务列表确认执行结果，避免重复提交。另起一台虚拟机复测，两次预览都返回 200，清理只提交一次，返回 202。审计依次记录了 Accepted 和 Succeeded。主机检查确认只删掉了候选镜像，另外两张测试镜像和原有镜像都还在。

另用隔离网络测试 MaintenanceHost，让上游等 7 秒再响应。原版的任务列表、详情和事件流都返回 503。将这三个 GET 请求的空闲超时调到 35 秒后，三项均返回 200。取消请求和无效任务 ID 仍按原来的 5 秒超时处理。这次测试复现了代理超时，首次失败的虚拟机没有留下足以判定原因的代理日志。

## 查看镜像详情

在「镜像」页点名称旁的「镜像详情」，可以查看系统架构、完整镜像 ID、仓库摘要、标签和引用它的容器。已停止的容器也会列出。点「查看关联容器」可打开按镜像 ID 筛选的容器列表。

列表只展示前三个标签。超过 20 个标签时，从详情里检查更新或推送，能选到后面的标签。详情只查询本机 Docker，不拉取镜像，也不查询远端仓库。没有仓库摘要时，无法仅凭本地标签确认镜像来自哪个仓库。

12 月 22 日，测试通过本机 HTTP 服务、签名 Unix 套接字和真实 Docker 读取了在用镜像。测试身份目录分别模拟匿名、普通成员、管理员和同一会话撤权，返回 401、403、200、403。管理员响应禁止缓存。测试没有连接真实 Authentik。复测需要本机 Docker 至少有一个使用本地镜像的容器。

```bash
WHALEDECK_TEST_DOCKER_DETAILS=1 dotnet test tests/WhaleDeck.IntegrationTests \
  --filter 'FullyQualifiedName~HostDirectoryGatewayTests'
```

模拟 Docker 接口另测了 26 个标签、22 个摘要、镜像被移除和 ID 不匹配。320 像素下，固定操作列曾挡住详情入口。改为窄屏随表格滚动后，320 和 1440 像素均可从详情选择第 21 个标签。浏览器使用测试接口。

## 从主机上的构建包生成镜像

默认没有可用的构建包。管理员先检查 Dockerfile 和全部文件，再登记 tar 包的 SHA-256。只登记可信代码。构建时 RUN 指令不能联网，但 Docker 仍可能从仓库读取基础镜像。离线测试可用下面的例子。

在空目录中以 root 身份运行以下命令。主机需安装 Docker Buildx 和支持构建的 Agent。

```sh
printf 'FROM scratch\nCOPY payload /payload\n' > Dockerfile
printf 'demo\n' > payload
tar -cf demo.tar Dockerfile payload
install -d -o root -g whaledeck -m 0750 /etc/whaledeck/image-builds
install -o root -g whaledeck -m 0640 demo.tar /etc/whaledeck/image-builds/demo.tar
sha256sum /etc/whaledeck/image-builds/demo.tar
```

在 `/etc/systemd/system/whaledeck-agent.service.d/image-build.conf` 写入以下两行，把占位文字换成上一步输出的 64 位小写摘要。

```ini
[Service]
Environment="Agent__ImageBuilds__demo=替换为摘要"
```

执行 `systemctl daemon-reload` 和 `systemctl restart whaledeck-agent.service`。在镜像页点“构建镜像”，选择 `demo`，填入未占用的标签，例如 `demo:v1`。确认摘要后提交，点“查看任务详情”跟踪构建进度或请求取消。成功后可以看到镜像 ID、标签和构建包摘要。

镜像页只显示最近一次提交的构建、拉取或清理任务。点“收起”不会取消任务，之前的任务仍可在任务列表查看。

- tar 包最大 128 MiB，最多 10000 个条目。根目录须有 Dockerfile，最大 64 KiB。不要放入链接、凭据、.env 或 .git 目录。
- 基础镜像使用 scratch 或固定 SHA-256。预览和执行都会核对构建包。换包后要更新配置，重启 Agent，再生成计划。
- Buildx 最长运行 15 分钟。失败或取消后，Docker 可能保留缓存或无标签镜像。先刷新列表再决定是否删除。构建期间避免从其他终端修改同名标签。

### 构建在哪一步失败

任务详情和事件记录会显示 Buildx 报告的指令和阶段内的步骤编号，例如“当前阶段第 2/4 步 · COPY”。多阶段构建会重新编号。Agent 每两秒检查一次正在执行的步骤，步骤变化时才写入。短任务可能直接显示结果。失败时以 Buildx 明确标记出错的步骤为准。没有步骤信息时，只显示错误类别。

- `COPY` 失败时检查源文件是否打包、是否被 `.dockerignore` 排除。跨阶段复制还要检查上一阶段的输出。
- `RUN` 失败时检查基础镜像里的工具和离线依赖。构建命令不能联网。

任务记录不保存 Dockerfile 命令参数、文件路径、构建阶段名和原始日志。单条进度消息超过 64 KiB 时跳过该条，仍以 Buildx 退出状态、镜像 ID 和标签检查判断结果。

### 取消构建

点击“取消任务”后，面板显示“正在取消”。主机确认前不要重新提交。若镜像已经生成并且标签核对成功，任务仍会显示成功。看到“已取消”后，刷新镜像列表再决定是否重试。

### 12 月 22 日的构建测试

Ubuntu 26.04 无网卡虚拟机里，普通用户在 `NoNewPrivs=1` 下直接调用 Agent。下面四轮测试都用本机 Docker 和临时仓库，关机后删除了系统盘和 ISO。每一轮都包含前一轮的检查。

| 新增检查 | 串口日志 SHA-256 | 复核参数 |
| --- | --- | --- |
| 缺文件时失败，补齐 256 KiB 文件后构建成功。重复提交返回同一任务，已有标签不能覆盖。核对缓存、推送摘要和拉回的文件。 | `e0231fcb642d48e2beeb22715c4ea013855a27f9f2b6497e0fbab49b19ab6b8b` | `--verify-build-push-log` |
| 缺文件时返回 `BuildStep:COPY:1/1`，重查结果相同。 | `d2610863e35b7989d70d31aa5c98da8cf9e4f7152906c0cfc1666cecf1ef6d57` | `--verify-build-step-push-log` |
| 命令持续 6 秒没有输出，结束前已读到 `BuildStep:RUN:2/2`。 | `f25937867da0cc900e024b19cae830778b54299c8861c125627bf173813d5123` | `--verify-build-progress-push-log` |
| 确认 91 秒的命令正在运行后请求取消。30 秒内返回已取消，重复提交、再次取消和重新读取磁盘记录的结果一致。检查命令、Buildx 进程、临时目录和目标标签均无残留。 | `d19d5dbfbd301d936808f7f7bb2fd5c19076eb40f63155731d8182f9fbf5549a` | `--verify-build-cancel-push-log` |

复核第四次记录用 `bash deploy/validation/validate_image_lifecycle_vm.sh --verify-build-cancel-push-log guest.log`。旧日志缺少运行中取消的证据，不能通过这项检查。

PostgreSQL 17 测试确认，进度百分比不变时 Worker 仍写入步骤，重复取消只生成一条消息。取消请求发出后，主机返回成功、失败或已取消，任务都保留对应结果。

Chrome 在 320 和 1440 像素宽度下使用本地测试接口复现了取消后页面不刷新的问题。后端返回空的 HTTP 202，原页面仍解析 JSON。修复后，任务页和应用备份页都能继续查询状态。安装包 `571c79aa` 尚未包含这些修改。

### 在安装后的面板上复测

给一次性 KVM 虚拟机添加 `-smbios type=1,serial=wd-installed-image-qa`。从已安装的系统盘创建临时写入层，在访客机里以 root 运行 `python3 -IB deploy/validation/installed_image_build.py --install`。它会登记一个只含 Dockerfile 和测试文本的构建包，并重启 Agent。已有构建目录时会退出。

在安装验收的 Playwright 脚本里，以管理员登录后调用 `installed_image_build.mjs` 导出的 `verifyInstalledImageBuild({ page, read, expect, login, lab })`。脚本先检查匿名访问和普通账号的权限，再通过面板构建 `installedqa:proof`。核对任务、镜像详情、两条审计记录和重复标签拦截后，才写入 `installed-image-build.json`。关机后删除临时写入层。

### 给刚构建的镜像添加本地标签

要一起测构建和标签，在新的临时写入层里按上节准备构建包，调用 `installed_image_tag.mjs` 的 `verifyInstalledImageTag({ page, read, expect, login, lab })`。它会先运行构建测试，同一台虚拟机上只调用一次。

脚本用构建任务返回的镜像 ID 选中表格行。确认前，镜像只能有 `installedqa:proof` 一个标签，且没有容器引用。确认后，从页面的“查看任务详情”打开任务，核对镜像 ID 和新标签 `installedqa:local`。Docker 必须同时保留两个标签。再检查一次同名标签应返回 409，整个过程只提交一次标签任务。

构建记录和标签记录分别写入 `installed-image-build.json`、`installed-image-tag.json`。后者保存两次任务的 ID，便于复查。验收后关机，删除临时写入层。

### 从任务页取消构建

另开一台临时虚拟机，使用相同的已安装系统盘和独立写入层，序列号设为 `wd-cancel-image-qa`。在虚拟机内运行 `python3 -IB deploy/validation/installed_image_cancellation.py --install`。脚本用本机的 sleep 和动态库打包，构建时无需联网拉取基础镜像。

在验收脚本中调用 `verifyInstalledImageCancellation({ page, read, expect, login, lab, guest })`。只给访客机检查命令增加一个固定选项 `image-probe`，运行上述 Python 脚本的 `--probe`，返回 JSON 文本。它通过 Agent 主进程查看私有临时目录。

脚本先在任务页选择「继续执行」，确认没有提交取消请求。等主机上确实有 sleep 和 Buildx 进程后，再点「请求取消」。刷新后任务应保持已取消，两个进程和构建临时目录都应消失，Agent 进程号保持不变，Docker 中没有 `cancelqa:proof`。审计记录和主机检查都通过后才写入 `installed-image-cancel.json`。

### 12 月 22 日，安装后取消构建

在 `1684ad57` 在线安装后的 Ubuntu 26.04.1 虚拟机里，浏览器提交了 1 次构建和 1 次取消。刷新后任务仍显示已取消，审计依次记录了 `Accepted`、`Canceled`。Agent 进程没有重启，sleep 和 Buildx 都已退出，构建目录从 1 个降到 0 个，未生成目标标签。未登录和无权访问的请求分别返回 401 和 403。

首次测试时，浏览器和外层脚本都请求了关机清理，第二次清理报错。改为只由外层脚本发起后，重新从已安装的系统盘创建写入层并复测。串口只有 1 条清理成功记录，没有失败记录。关机后已删除写入层、两份临时 ISO 和测试私钥。

## 查看构建缓存

管理员在「镜像」页点「查看占用」，可以按 3、7、30 或 90 天查看闲置缓存。切换天数沿用同一次统计。Docker 没有记录上次使用时间时，按创建时间算。

闲置统计只包含未占用、未共享的普通缓存，排除挂载缓存和时间异常的记录。Docker 给出的预计可回收容量覆盖范围更广。两项有重叠，不能相加。查看占用不会删除缓存。

## 验收记录

2026 年 12 月 22 日，宿主机 Docker 返回 3,270 条构建缓存。启用真实 Docker 查询后，空间统计单元测试 12 项通过，签名 Unix 套接字集成测试 1 项通过。Chrome 用模拟接口检查镜像页和主机页，320 和 1440 像素下共 4 项通过。

2026 年 12 月 22 日，隔离的 Docker 接口测试覆盖了同容量镜像替换、清理途中被已停止的容器引用、缺少删除回执和全部删除成功。重复提交相同任务不会重复删除。宿主机 Docker 只做只读检查。

在隔离的 PostgreSQL 17 上，`NativeImageCleanupTests` 执行了数据库迁移，调用 Worker 写入任务和审计表，再重新查询。成功、中途失败和回执无效三种结果均符合预期。迟到的成功消息未覆盖原记录。该测试使用构造的 Agent 响应，尚需验证实际部署后的完整调用过程。

## 给镜像加本地标签

在镜像列表点“添加标签”，输入带版本号的名称，例如 `team/app:1.2.0`。点“检查标签”，核对源镜像 ID 和新标签，再点“确认添加”。任务成功后刷新列表。原标签仍然可用，加标签不会上传镜像。

提交后点“查看任务详情”，可以看到新标签和本地镜像 ID。若出现 `IMAGE_TAG_RECEIPT_INVALID`，说明返回结果缺失或与请求不符。先刷新镜像列表，检查标签实际指向的镜像，再决定是否重试。

在独立 PostgreSQL 18 实例中，Worker 分别处理了合法回执、标签不符、镜像 ID 不符、格式错误、多余字段、失败和取消七种情况。测试逐项核对任务表、审计记录和任务查询结果。任务结束后再收到成功回执，原结果保持不变。浏览器测试用模拟接口检查了标签和推送的任务入口。

Agent 按完整镜像 ID 操作，拒绝受保护的镜像、平台保留名称和未获准的仓库。目标标签已存在时，请换个名字。执行前会再检查一次，执行后会核对新标签指向的 ID。Docker 的检查和写入是两次调用，请避免同时在其他工具里改动同名标签。

2026 年 12 月 22 日，使用隔离的 Docker 接口测试目标被占用、源镜像消失或转为受保护、确认后修改参数、返回错误 ID 和重复提交。Chrome 在 320 和 1440 像素宽度下通过重名提示、修改后重新预览、确认和提交检查。这轮浏览器用例使用模拟 API。

12 月 23 日，在 `6b1a2e37` 安装盘的临时副本上，管理员从面板构建镜像并添加标签。两次操作各提交一次，任务 ID 不同，镜像 ID 相同。每个任务均有受理和成功审计。两个重名预览均返回 409，匿名和普通账号读取构建记录分别返回 401 和 403。开发空间目录另有一次 403。浏览器错误为 0，虚拟机正常关机。串口日志 SHA-256 为 `34ee275c2c0909e83972af3a38df6c8cba12730fada9065d6c796bb0dc4ff0cc`。

## 在无网卡虚拟机里复测

2026 年 12 月 22 日，Ubuntu 26.04.1 amd64 测试机使用 Docker 29.10.1。首次导入镜像时挂载 OverlayFS 失败，内核 7.0.0-44-generic 缺少 overlay 模块。第二次在独立测试机里使用 VFS，Agent 预览只列出一个 7 B 的镜像，删除回执中的 ID 与预览一致。用 Docker CLI 复查，目标已删除，带保留标记的镜像、已停止容器及其镜像、带标签的镜像和数据卷都还在。宿主机没有执行清理。

这次运行只测了清理。7 B 是测试镜像大小，没有测量实际释放的磁盘空间。串口日志 SHA-256 为 `f79b8e4b5cd42ea5bfad2ca3e992ba9ff8504b82479fc36f6767687e0fb06ff0`。

下面的脚本还会给镜像加第二个标签，验证重名时不能覆盖，并用同一个任务 ID 重放清理请求。需要 KVM、QEMU、genisoimage、isoinfo、dpkg-deb 和 .NET 10 SDK。先还原 Agent 的项目依赖，使用已校验的 Ubuntu Server 云镜像和同架构发布包中的 Docker 软件包（含 Buildx）。把测试目录放在有充足空间的数据盘上。

```bash
bash deploy/validation/validate_image_lifecycle_vm.sh \
  "$UBUNTU_QCOW2" "$RELEASE_ROOT/payload/packages" "$QA_DIR"
```

测试机关机后，脚本会核对 `guest.log` 里的存储驱动和四条结果。加测拉取时还需要 `WD_PULL_VERIFIED`。QEMU 正常退出、串口最后一行确认关机后，脚本删除本次生成的虚拟磁盘、启动光盘和解包的 SDK、Docker、仓库服务。即使检查失败，也只保留 Agent、探针、校验文件、启动配置和串口日志，脚本仍返回失败。无法确认关机或目录归属时不删除。

| 标记 | 核对内容 |
| --- | --- |
| `WD_TAG_VERIFIED` | 新标签指向源镜像，另一个镜像不能使用同名标签 |
| `WD_RECEIPT_VERIFIED` | 删除清单、回执、重放结果和剩余镜像一致 |
| `WD_CACHE_VERIFIED` | 无网卡环境中从 scratch 构建镜像。Agent 统计条数与 Docker CLI 一致，四档闲置记录均为零 |
| `WD_IMAGE_LIFECYCLE_DONE` | Docker CLI 独立核对了两个标签、容器、镜像和卷 |

脚本直接调用 Agent 的 Docker 操作。它不覆盖登录、浏览器提交、Worker 调度或生产主机的存储驱动。

## 检查仓库里的标签有没有变化

在镜像列表点“检查更新”，选好标签后点“开始检查”。只有这一步会让 Docker 查询仓库。检查不会拉取镜像、改动标签或重启容器。镜像列表目前最多显示每个镜像的 20 个标签。

- 仓库摘要与本地一致，表示本地已有该摘要。
- 摘要不同，表示标签指向的内容有变化。可能是升级、回退，也可能是多架构索引发生变化。
- 没有对应仓库的本地摘要时，页面提示无法比较。不会拿镜像配置 ID 代替仓库摘要，也不会查询其他仓库来猜测结果。
- 仓库不可用或需要登录时，检查无法完成。若查询期间本地标签变化，请先刷新镜像列表。

仓库摘要有变化时，非保护镜像可以点“按摘要拉取”。核对仓库名和完整摘要后点“提交拉取”。即使标签随后指向其他版本，任务仍按确认的摘要下载，不改原标签，也不重启容器。取消确认不会提交任务。

2026 年 12 月 22 日，本机 Docker 查询公开的 `postgres:17`，本地摘要以 `d74eeac9` 开头，仓库摘要以 `1b1eb5b6` 开头。首次 Agent 检查在 12 秒超时。单独测量时，本地读取约 0.09 秒，仓库查询约 16.75 秒。改为只检查选中的标签，Agent 和页面分别等待最多 25 秒和 30 秒。复测时，真实查询通过，检查前后本地镜像 ID 相同。

复测真实仓库需要本机已有 `postgres:17` 并允许 Docker 访问公开仓库。以下测试不会拉取缺失镜像。

```bash
WHALEDECK_TEST_PUBLIC_POSTGRES_TAG=1 dotnet test tests/WhaleDeck.UnitTests --filter FullyQualifiedName~ImageUpdateTests
```

Chrome 录入模拟响应，覆盖 320 和 1440 像素宽度下的切换标签、摘要变化、摘要一致、无法比较和无效响应。首次运行超时，调整选择框的点击位置后按原时限重跑通过。外层代理此前只等 5 秒。改为 35 秒后，[安装包代理对照测试](DEVELOPMENT_WORKSPACE_VUE.md#代理超时对照测试)中的 17 秒模拟查询返回 200。尚未在安装后的管理页面完成真实仓库查询。

### 12 月 23 日，按仓库摘要拉取

Chrome 在 320 和 1440 像素宽度下使用模拟接口，检查切换标签、取消确认、普通拉取和按摘要提交。受保护镜像和格式错误的摘要均不显示拉取入口。首次用例在选择新标签之前就检查结果，第二次使用了无效任务编号，修正后 7 项通过。Agent 使用模拟 Docker 接口的 9 项测试通过。

在无网卡虚拟机中，Agent 向回环仓库推送测试镜像。脚本重新计算清单摘要并与推送回执比对，删除本地测试标签，再按摘要拉取。重放得到同一任务和回执，本地没有新增原标签。随后按标签拉取，镜像 ID 与按摘要拉取的结果一致，从容器复制的文件与源文件逐字节一致。测试探针首次编译因变量重名失败，改名后重跑通过。串口日志 SHA-256 为 `d3a6ec6801b2d41cecd825932fe88f5d5f5e02f3534766a83b84ead843daf8f2`。

这轮真实 Docker 测试直接调用 Agent。新版面板从检查到按摘要拉取的完整流程仍需实装验证。

在下文的面板拉取脚本上追加测试时，保存 `verifyInstalledImagePull` 返回的首轮结果，再把同一组参数和该结果交给 `verifyInstalledDigestPull`。仅在隔离客机中映射两个固定命令。

- `digest-change` 执行 `installed_image_pull.py --prepare-change`。向回环仓库推送带新配置的镜像，移除用于推送的本地别名，检查本地短标签仍指向旧版本、新镜像已不在本地。
- `digest-probe` 执行 `installed_image_pull.py --digest-probe`。从 Docker 读取原标签和新摘要对应的 ID，并从仓库独立核对清单、镜像层和文件。

浏览器应显示旧摘要和新摘要。确认之前拉取请求数为 0，确认之后为 1。核对两个拉取任务的编号、摘要、镜像 ID 各不相同，新任务回执中的目标为完整摘要引用。结果写入 `installed-image-digest.json`。

## 2026 年 12 月 22 日联合测试

无网卡 Ubuntu 26.04.1 虚拟机使用 `f2eda37a` 的 Agent 和 Docker OverlayFS 存储驱动。Agent 添加了第二个标签，拒绝了另一镜像的同名请求。清理只删除预览中的一个镜像，重放返回原操作 ID 和相同回执。随后 Docker CLI 核对了保留镜像、停止容器、数据卷和新旧标签。三条标记按序出现，虚拟机正常关机。

第一次生成测试光盘时目录被合并到根目录。修正后核对了 379 个路径，虚拟机也通过了文件校验。测试过程中修改宿主脚本，导致 Bash 在虚拟机关机后从错误位置继续读取，命令以 127 退出。按修改前后的文件字节位置复查，原本读取标记的位置变成了字母 `a`。单独重跑原检查通过。

启动前会读完整个函数。复核旧版三条标记的串口日志时用 `--verify-legacy-log`。含构建缓存检查的新日志用 `--verify-log`。

```bash
bash deploy/validation/validate_image_lifecycle_vm.sh --verify-legacy-log "$RUN_DIR/guest.log"
```

旧版日志检查通过了原始日志和缺失、重复、乱序、未知驱动等反例。未使用新版宿主脚本重跑完整启动流程。日志 SHA-256 为 `3d1d738c9065de5ac5f826d0a8a1c199b1ce935cafd78051b2eb2d948eb3c30d`。此次联合测试不包含后续提交的仓库摘要检查。

### 12 月 22 日，构建缓存

第一轮用 Buildx 从空白镜像构建，Docker CLI 和 Agent 的缓存条数一致。串口中 Buildx 的颜色重置和光标恢复指令紧贴 `WD_CACHE_VERIFIED`，宿主脚本以 1 退出。改用纯文本进度后，检查器也能识别旧日志中这一对控制符，仍拒绝其他前缀。原始日志的 SHA-256 为 `b5dd59afbc01ea4f1a37f64ad92c67333bb4059388f5709c97733a89a12ad276`。

第二轮在构建前检查空缓存，Agent 未能返回零条。另开一台干净的虚拟机，Docker CLI 显示 `Build Cache 0`，接口返回 `"BuildCacheUsage": {}`。主机页和镜像页现在都识别这种空对象。整个字段缺失且没有旧版数组时，仍然报告无法统计。

第三轮使用 Ubuntu 26.04、OverlayFS 和随包 Docker，在没有网卡的虚拟机中先验证空缓存，再构建含 256 KiB 随机文件的镜像。Agent 返回的条数与 Docker CLI 一致，四档闲置条数和容量均为零。标签、删除回执和重放检查通过，测试机停止 Docker、卸载测试盘并关机，宿主脚本退出码为 0。日志 SHA-256 为 `17762aeaff438d656b42ce609e8106e162d30486314455cb80cde69731a029f0`。单独编译测试程序时有 Google.Protobuf 程序集版本警告 CS1701，Agent 构建无警告。

### 12 月 22 日，从虚拟机内的仓库拉取镜像

给脚本传入第四个参数即可加测推送和拉取。使用 Ubuntu 26.04 amd64 的 `docker-registry` 包，版本为 `2.8.3+ds1-2build1`。脚本核对包的 SHA-256，解包到测试目录。宿主机不需要安装或启动仓库服务。

```bash
bash deploy/validation/validate_image_lifecycle_vm.sh \
  "$UBUNTU_QCOW2" "$RELEASE_ROOT/payload/packages" "$QA_DIR" "$REGISTRY_DEB"
bash deploy/validation/validate_image_lifecycle_vm.sh --verify-digest-pull-log "$RUN_DIR/guest.log"
```

早期测试用虚拟机里的 Docker CLI 将测试镜像推送到回环地址上的临时仓库，再移除本地测试标签。Agent 从该仓库拉回镜像，重复请求返回原操作 ID。通过 Docker CLI 从拉回的镜像中复制出 256 KiB 测试文件，与原文件逐字节比对一致。

另一个标签只存在于本地。拉取该标签时，Agent 返回 `IMAGE_PULL_NOT_CONFIRMED`，原镜像 ID 不变。测试覆盖了 Agent 拉取，未验证面板推送或外部仓库认证。

本次五条标记齐全，虚拟机已关机，宿主脚本退出码为 0。串口日志 SHA-256 为 `af892f26a35e48e5e6b6cb5a612b866cef3c09f2ab3231cb6d45ab1fc31aef46`。

### 12 月 22 日，测试结束后清理临时文件

无网卡虚拟机完成五项检查并关机，宿主脚本退出码为 0。已核对 `root.qcow2`、`seed.iso`、`media/sdk`、`media/docker` 和 `registry` 均已移除。目录剩余 15 MiB，保留的串口日志再次通过拉取检查。日志 SHA-256 为 `4dd391bada993f3be8ffcca3ed8bb9c5dd42b8c0af331b9ac77ca805f75814f3`。

目录标识不一致、未见关机记录或清理目标为符号链接时，测试脚本拒绝清理。

## 推送已有标签

推送默认关闭。管理员先给 Agent 指定允许推送的完整仓库路径。以 `ghcr.io/team/app` 为例，在 `/etc/systemd/system/whaledeck-agent.service.d/image-push.conf` 写入以下配置。

```ini
[Service]
Environment=Agent__ImagePush__0__Repository=ghcr.io/team/app
Environment=Agent__ImagePush__0__Credential=wd-registry-team
LoadCredential=wd-registry-team:/etc/whaledeck/registry-team.json
```

凭据文件只允许 root 读取，使用 JSON 对象，包含三个字符串字段。把 `repository` 设为相同的仓库路径，`username` 填仓库账号，`password` 填仅能推送该仓库的令牌。不要把文件放进源码或安装包。运行 `systemctl daemon-reload` 和 `systemctl restart whaledeck-agent.service` 使配置生效。增加仓库时依次使用下标 1、2，每条路径只配置一次。暂不支持向 Docker Hub 推送。

在镜像列表里选已有标签，例如 `ghcr.io/team/app:v1`。如果还没有这个标签，先给镜像添加本地标签。核对镜像 ID 和目标后再确认。仓库会收到整个镜像，包括旧文件层。远端同名标签可能被覆盖。推送时请勿在别处改动标签。

任务成功后可查看仓库摘要和本地镜像 ID。两者指向不同内容。若任务无法确认结果，先到仓库核对标签和摘要，再决定是否重试。

### 12 月 22 日，核对推送摘要

在无网卡虚拟机中，Agent 向明确配置的本机测试仓库推送已有标签。单独下载仓库清单，计算出的 SHA-256 和推送回执一致。随后移除本地标签并重新拉取，文件比对通过。串口日志 SHA-256 为 `6389b351ed88be756886455237439fe0db6f2578876025281fd339f654c0c305`。旧版仅拉取日志仍用 `--verify-pull-log` 检查。

独立 PostgreSQL 17 测试核对了任务和审计记录。标签、镜像 ID 或摘要有误，以及多出字段时，Worker 都拒绝成功回执。迟到的结果没有覆盖已结束的任务。320 和 1440 像素下的四项浏览器测试使用模拟接口。安装后的面板推送见下文回环仓库记录。外部仓库认证尚未实测。

推送认证另用本地模拟 Docker 接口测试。测试进程只读取临时目录里随机生成的凭据，核对了仓库地址、账号和令牌。凭据文件不存在、指向其他仓库或是符号链接时，均未发起推送。此项没有访问外部仓库。

### 从已安装的面板推送到虚拟机内的仓库

在一次性虚拟机里给已安装的系统盘加临时写入层，设置 `-smbios type=1,serial=wd-push-image-qa`。使用与无网卡测试相同的 docker-registry 2.8.3 软件包，命名为 `registry.deb`，和 `installed_image_push.py` 一起放到只读测试介质。脚本会核对软件包摘要，在本机回环地址启动空仓库，导入只含 `proof.txt` 的镜像。不要传入业务镜像、账号或外部仓库。

1. 在访客机里以 root 运行 `python3 -IB installed_image_push.py --install`。只给验收脚本开放固定的 `image-probe` 命令，执行同一脚本的 `--probe`。
2. 管理员登录后调用 `installed_image_push.mjs` 的 `verifyInstalledImagePush({ page, read, expect, lab, guest })`。预览前后仓库里都不能有目标标签。确认后只提交一次任务。
3. 检查 `installed-image-push.json`。脚本从仓库读取清单和文件层，核对摘要、文件内容、任务详情及两条审计记录。默认从“查看任务详情”进入任务页。复测旧版 `1684ad57` 时使用 `legacyJobLink: true`，核对提交提示里的任务 ID 后直接进入任务页，记录为 `taskShortcut: false`。
4. 关机后删除临时写入层、测试介质和临时密钥。回环仓库不使用凭据，这项测试不覆盖外部仓库登录。

### 12 月 22 日，面板推送复测

在 `1684ad57` 在线安装的临时写入层里，管理员从浏览器推送一次。预览前后仓库均无目标标签。独立读取的清单 SHA-256 为 `17e0f0363f6c2743493b1674f23f42d6fadbf46826cd21caabc9645cb4e6f1b0`，与任务页和回执一致。镜像层里只有预期的测试文件，内容一致。审计记录为 `Accepted`、`Succeeded`。旧版通过任务 ID 打开详情，没有测试新版快捷入口。

浏览器退出后，测试代理还有一条连接未关闭。通过验收脚本的固定结束命令关机，串口记录一次清理成功。外层脚本退出码为 0，写入层、临时介质、仓库软件包副本和测试私钥均已删除。

12 月 23 日，`6b1a2e37` 的面板向虚拟机内的仓库推送一次。点击“查看任务详情”进入对应任务，核对清单、镜像层、文件和受理、成功两条审计。浏览器错误为 0。开发空间目录请求另有一次 503，见[开发空间导航记录](DEVELOPMENT_WORKSPACE_VUE.md)。虚拟机已关机并删除写入层。串口日志 SHA-256 为 `4ce5bf41dfc8e9325402424ff16594c9106be60bde80db70bd4b99bf4e3df340`。

### 12 月 22 日，核对拉取任务中的本地镜像 ID

在无网卡的 Ubuntu 26.04 虚拟机中，Agent 从回环地址上的仓库拉回测试镜像。回执中的名称与请求一致，镜像 ID 与 Docker 查询结果相同。重复请求返回同一操作 ID 和回执。远端标签不存在时，任务失败，回执为空，本地同名镜像未变。串口日志 SHA-256 为 `f4b03387fd9db9bb8a112a535e184b1af5cbe29b9e5b55f87ba6cf5702c2e3f2`。可用脚本的 `--verify-build-cancel-push-log` 复核。

另用 PostgreSQL 核对任务、审计与查询结果。名称不符、ID 格式错误或回执多出字段时，Worker 记录 `IMAGE_PULL_RECEIPT_INVALID`，不展示回执内容。重复上报只保留一条终态审计。

Chrome 在 320 和 1440 像素宽度下均能从镜像页打开任务，看到名称和完整 ID。这两种宽度的用例使用模拟接口。安装后的面板实测见下文 12 月 23 日记录。

### 在已安装的面板上复测拉取

只在上述一次性推送虚拟机里运行。QEMU 使用 `restrict=on`，外部仓库不可达。将 `installed_image_pull.py` 和 `installed_image_push.py` 放在同一张只读测试盘。

1. 运行推送脚本的 `--install` 后，执行 `python3 -IB installed_image_pull.py --prepare`。它检查虚拟机标识和已有的镜像源，在临时系统盘上为 Docker 设置回环镜像源，再重新加载配置。退出后删除写入层。
2. 将固定命令 `pull-probe` 绑定到 `python3 -IB installed_image_pull.py --probe`。此命令只读，核对镜像 ID、仓库清单和镜像层内的文件。
3. 推送测试通过后，在同一管理员会话中调用 `verifyInstalledImagePull({ page, read, expect, lab, guest })`。脚本先确认本地没有 `wd-guest-fixture:verified`，再从面板提交一次拉取，点击任务链接，比对 Docker、任务回执和两条审计记录。
4. 检查 `installed-image-push.json` 和 `installed-image-pull.json`。两次操作应有不同的任务 ID，镜像 ID、清单摘要、镜像层摘要和文件 SHA-256 均应相同。

以下命令只验证测试脚本。安装后的结果另记。

```bash
python3 -B -m unittest discover -s deploy/validation -p 'test_installed_image_pull.py'
node --test deploy/validation/test_installed_image_pull.mjs
```

12 月 22 日，在 `1684ad57` 的已安装系统盘副本中验证了回环镜像源和真实面板拉取。管理员登录后推送一次，确认本地没有短名称标签，再点击“提交拉取”。接口返回 202，任务完成，Docker 查询的 ID 与推送前相同，仓库清单摘要未变。浏览器和 API 错误均为 0，访客机清理后正常关机。串口日志 SHA-256 为 `c1fbc2935e1addb40d92bf9ece82f809471e6830b74b5200dc9f9cc72734898c`。

该版本没有新版拉取回执。上述诊断没有验证新版任务链接、回执和终态审计，这些项目已在 12 月 23 日用 `87098c46` 复测。

### 12 月 22 日，拉取前拒绝错误请求

以前 Agent 会去掉名称前后的空格，只读取 `image` 字段。多传参数或带空格的名称可能先触发 Docker 拉取，任务回执却无法和请求匹配。现在服务端在入队前核对镜像引用和参数，Agent 在调用 Docker 前复查。面板收到校验错误后保留输入内容。

- 无网卡虚拟机向 Agent 提交有效镜像名和一个多余字段，任务失败，回执为空，目标标签没有出现在本地。随后只提交镜像名，拉取、回执重放、文件比对通过。串口日志 SHA-256 为 `7914472a70222368fa2b2b6363a11ff65e76054390f64ef96d680ba8887352fc`。
- PostgreSQL 独立测试 3 项通过。错误请求未写入任务、审计或发件箱。用同一幂等键更正名称并重复提交，任务 ID 相同，仅新增一条发件箱消息和一条受理审计。
- Chrome 在 320 和 1440 像素下用模拟接口返回 400，确认输入框可继续编辑，改正后能看到任务详情和镜像 ID。

首轮探针因局部变量重名编译失败，改名后通过。集成测试并行构建时 MSBuild 子进程退出，改用单节点后构建通过。独立数据库首次启动时初始化工具找不到默认套接字，保留容器内默认套接字并增加测试专用套接字后通过。测试容器已移除。

### 12 月 23 日，在已安装的面板上推送和拉取镜像

从 `87098c46` 在线安装盘创建一次性副本，使用虚拟机内的回环仓库。管理员从面板推送一次、拉取一次，两个任务 ID 不同。通过任务链接打开详情，核对完成回执。两个任务各有一条 `Accepted` 和一条 `Succeeded` 审计记录。

推送和拉取的镜像 ID、清单摘要、镜像层摘要和文件 SHA-256 全部一致。浏览器和 API 错误均为 0。虚拟机正常关机，临时副本已删除。串口日志 SHA-256 为 `f0690639e0ed5f553d88df4d5dee400ab962efdeaeb06ca30a89d9f0af2985b7`。
