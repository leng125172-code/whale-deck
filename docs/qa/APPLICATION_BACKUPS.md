# 应用备份实施与验收

> 历史证据口径（2026-10-30）：本页的版本、测试、状态、下一步及70/76项或租户等范围描述只对应其记录批次；不代表当前部署或恢复已移出需求。当前按[59项及用户追加目标](../GOAL_P0_P5.md)与[单工作站范围](../SCOPE_SINGLE_WORKSTATION.md)推进；最新已记录状态见[实施状态](../IMPLEMENTATION_STATUS.md)。原验收、未验收与失败事实不改写。

## 采购单备份与试恢复

2026 年 12 月 22 日，在安装了 `c7f9ac90` 的在线虚拟机上，从面板安装采购单生成器，写入测试订单，再重建容器。原订单和 Excel 文件仍可读取。备份预览返回 HTTP 200，确认提交返回 202，任务成功。关闭再打开备份窗口，仍能查到同一次试恢复。

试恢复报告显示 4 个文件、169,863 字节、1 个命名卷。浏览器下载归档后，在隔离环境中恢复出 4 个文件，SQLite 完整性检查通过，订单和 Excel 标题与原数据一致。下载前后原容器和订单内容未变。

这轮使用 `7f1c18f4` 的浏览器脚本，只比对了恢复文件数。后续脚本还会独立统计解压字节数和卷数，并在虚拟机重启后核对备份记录、归档摘要和试恢复任务。页面刷新测试使用模拟接口，不能代替虚拟机重启。

## 采购单备份预览返回 409 时怎么查

先看请求是否停在 `POST /api/v1/applications/backup/plan`。预览失败时还没有提交备份任务。若提示 `AGENT_PRECONDITION_FAILED`，在宿主机执行 `journalctl -b -g APPLICATION_BACKUP_PLAN`。新版脚本会把错误类别和脚本行号写到本机日志，排查时请对照已安装的脚本版本。

2026 年 12 月 22 日，`571c79aa` 的采购单安装成功，预览失败。直接用 Agent 账号调用相同命令能成功。加上服务的 systemd 限制后，容量查询和预览都失败了。调用栈显示，程序在打开登记目录时就收到了内核不支持 `openat2` 的错误。这个内核在服务外可以正常执行该调用，详见[文件备份预检的同类问题](WEBSITE_MANAGED_ANCESTOR_ACCESS.md)。

修复后，受限的临时服务负责读取备份目录、查询容量、预览、校验和导出。Agent 的限制保持原样。服务只运行固定脚本，继续核对挂载点、文件系统和目录身份。导出时只给锁文件所在的状态目录增加写权限，归档目录保持只读。

在同一安装盘的无网卡副本里，先复现两项失败，再替换宿主脚本。容量查询、暂停写入后备份、校验和清理预览通过。错误摘要的下载返回失败，输出 0 字节。正确下载返回 81,928 字节，长度和压缩包摘要均吻合。测试只使用合成采购数据。

## 状态

新版 P0 运行时 `ad4f0d8` 已部署。Root journal/清理 schema 安全修复，以及原生共享卷/失效计划/SIGKILL 恢复/损坏归档拒绝均经验证，详见 [P0 恢复验收](P0_RECOVERY.md)。开发版的下载、导入和隔离恢复见[操作说明和测试记录](APPLICATION_ISOLATED_RESTORE.md)。下方记录对应历史版本。

最终运行时 `723ba55` 包含手机容量规则提示修正，补充 34 项容量/布局回归通过；部署正常结束，真实容量/协议/迁移/OpenAPI 复验通过。下面的版本为各功能实施和验收基线，不是当前运行时回退。

2026-10-13 容量告警运行时 `a9deae8` 已发布，协议 `1.15`；应用备份主体沿用已验收的 `adf5068`。每策略 HDD 容量告警新增签名只读采集、预警/临界、去重、静默、未知保护、恢复与禁用处理，见 `BACKUP_CAPACITY.md`；真实 HDD 字节对照和隔离 PostgreSQL 合成状态验收分开记录，不以测试填满生产磁盘。应用策略一致性 migration、每日及备份后保留清理、独立清理 journal/部分结果恢复、Expired 历史投影与应用备份前端已上线。验收清单：备份/实时与暂停模式切换/指定归档校验/保留天数和份数/清理计划及二次确认/取消原任务/关闭重开/6 秒轮询；截图检查 320/390/1045/1440/1920px 明暗主题、长 SHA256、内部滚动和固定可见 footer。异常检查含 403 清空并禁止操作、503 保留旧历史且显示错误、迟到响应与关闭后的确认不得提交。浏览器验证使用本地 fixture；后端策略、归档与权限另经真实工作站验证，二者不是同一份证据。

本轮 GLM Flash 只读定位：输入 440610（缓存 390912）、输出 5036，176655ms，一次成功/无重试、实际费用未知，路由器保留计量。其“检查文件中没有保留份数执行”的范围不能推广为已有数据库原生适配器没有清理；仅采用核实过的应用策略/页面定位，实施与安全判断由 GPT 完成。

宿主机归档适配器已接入固定 helper、独立 systemd 服务、Agent RPC/API/Worker。真实临时应用验收通过配置/data/独占卷、手动记录、只读校验、取消后恢复、Agent 重启接续原任务、策略启用确认/调度/禁用/并发版本与保留清理；原生强杀、共享卷、损坏归档和失效计划在 P0 已补证。**真实主机断电和更广范围组合仍待验证；容量状态转换已有隔离库验证，没有生产 HDD 饱和演练。** 不把已有数据库备份或配置仓库快照称为普通应用完整备份。

归档设计覆盖三类批准数据：`compose.yml/.env/manifest.json`、本应用固定 `data` 目录、当前挂载或具有该 Compose 项目所有权标签的本地命名卷。容器可写层、tmpfs 与外部服务明确排除。HDD 固定目标为 `/data/DockerData/whaledeck/application-backups`，私有目录 0700、归档及元数据 0600；该版本未提供恢复或文件下载入口。

## 当前代码约束

- `whaledeck-application-backup.py` 只接受固定 verb、slug、UUID、模式和指纹，不接收任意路径、命令或 Compose 文本。根权限只在正式固定 helper 安装后提供；正式安装前不能将源码接线视为运行时可用。
- CLI `run` 还必须属于与 job UUID 完全匹配的专用 systemd cgroup；普通临时 sudo 命令不能绕过正式恢复接线直接暂停应用。
- 根注册表与 Docker 名称/标签双重拒绝核心容器。共享卷、跨应用挂载、带 driver options 的卷、符号链接配置/路径均拒绝；未挂载卷的名称前缀不足以证明所有权，还须项目标签一致。
- 计划使用私有能力密钥 HMAC 绑定源文件和资源，不公开 Secret 的低熵散列或配置值。预检不暂停、无归档写入。
- `live` 明示文件可变；`quiesced` 先持久化恢复 journal，再暂停原来运行的项目成员。成功、失败或取消均应恢复这些成员，不能解除原本被人工暂停的状态。**文件系统暂停不等于数据库事务一致性**，数据库应使用其原生备份适配器。
- 流式 gzip/tar 有文件数、总字节、文件名长度及校验名字内存上限，不跟随源符号链接，不接受设备/FIFO。校验只读、不解压，检查 tar 范围与 SHA256。
- HDD 使用率和最小空闲容量在写入期间每秒或每 16 MiB 压缩输出重新检查，越过阈值停止写入、清理本任务 partial 并恢复原暂停成员，不能仅在开头检查容量。
- `.partial` 在失败时精确清理；已完成归档不自动删除。恢复只处理本任务 journal 中仍存在、仍归属原项目且未受保护的容器。

## 已验证约束与剩余扩大验收

1. 固定 root helper 枚举、独立 systemd 有界执行、ExecStopPost 与开机/定时恢复已安装；取消和 Agent 重启通过。已在存活服务期间记录实际 CPU/内存/沙箱属性，不能把服务被 collect 后返回的默认属性当作运行证据；强杀归档服务/断电恢复演练仍待完成。
2. Agent 原生预检/执行/校验/取消、单次计划绑定与 1.14 RPC 能力、Application 权限/确认/幂等/资源锁及 Worker 记录投影已接线，真实 PostgreSQL 记录、匿名 401、普通用户记录/策略/配置读取 403 通过。扩大真实权限与失败场景仍待完成。
3. 应用卡片/详情备份入口、范围与一致性确认、任务进度、历史、校验及策略。暂停可能影响服务，必须二次确认。HDD 容量与失败提示不能省略。
4. 自动策略、保留清理与告警；不能以手动归档代替计划任务功能。清理只针对验证过的本应用备份集合，不能删除应用运行数据。
5. 独立临时应用真实 Env/Cmd/bind/卷数据、gzip 内容和 SHA256 对照；核心/普通用户拒绝、共享资源拒绝、失效指纹、取消、失败恢复、损坏归档、预算上限与数据不泄漏。
6. Vue 正常点击、明暗主题、320/390/1045/1440/1920px、空/错误/权限过期、迟到响应和弹窗按钮；逐项截图复核。

## 隔离验证

`python3 -m unittest discover -s tests -p test_application_backup_helper.py -v` 使用临时目录和 fake Engine，不调用真实 Docker 或 root helper。Windows 不支持的 POSIX symlink/flock 检查必须在 Linux 补测，不能把跳过记为通过。真实归档使用独立脚本 `deploy/validation/validate_application_backups.py`，不得以隔离检查代替。

2026-10-13 最终源码 `f0c82a0` 在 Linux 工作站隔离检查 18 项全部通过，包含真实 POSIX flock、symlink、63 字符 slug 上限和专用 systemd cgroup 护栏检查；Windows 为 16 项通过、2 项跳过。测试只使用临时目录和 fake Engine，未安装 helper，未暂停或重建任何现有容器。工作站仍使用上一轮 `a3a7971` 运行时，11 个核心容器健康；本次源码同步不等同备份入口上线。

GLM Flash 仅定位公开源码。其“手动备份没有 BackupRecord”的结论与当前 `JobRepository.EnqueueAsync` 不符，已由 GPT 直接核实并拒绝采用；实现和安全边界均由 GPT 负责。

本轮只读外援计量：`glm-5.3-flash`，一次成功、无重试，输入 1084105 Tokens（缓存命中 1024704），输出 6315，耗时 187897ms。资源包实际扣费未由响应返回，不记作 0；路由器已保存原始计量。

本轮后端接线 Release 构建 0 警告/0 错误，348 项单元测试与 62 项集成测试通过。Windows 归档隔离测试 21 项通过、2 项 POSIX 跳过；Linux 与真实系统服务仍须在发布后补测。只读外援 `glm-5.3-flash` 检查 Worker/JobRepository/GovernanceRepository 的现状，输入 195170 Tokens（缓存 156544）、输出 4773、125957ms、一次成功/无重试，实际费用未返回；所有实现与复核由 GPT 完成。

`1a14b05` 已发布，Linux 隔离 23 项通过，真实配置/bind/卷归档、0600、SHA256、记录与校验已通过。取消验收发现 Worker 并发保存冲突后丢失 Agent handle，误报 CanceledBeforeDispatch，而原服务仍运行；当前正在修复发送前持久化稳定操作 ID 和取消收尾。该轮临时应用及其测试数据已精确清理，核心容器未改变。整条备份链路尚未验收通过，前端、策略与保留清理仍未实现。

## 2026-10-13 修复后运行时验收

- `d7b7075` Release 0 警告/0 错误，349 项单元测试 + 62 项集成测试通过；Linux 归档隔离 23 项通过，包含持锁时恢复不得 unpause、释放锁后恢复。
- 固定 update 流程完成 Host 安装与 API/Worker/Gateway 覆盖部署，部署单元最终 inactive/dead、Result=success、ExecMainStatus=0。恢复 timer active，普通 user 全量 sudo 仍禁用；长期固定 helper 权限未扩大。
- 临时 `wdv-backup-4d5d603f4144` 使用真实 Authentik Cookie/CSRF，经 API → Worker → Agent → UUID 绑定服务运行。配置 Secret 仅在测试私有归档内读取，任务/audit 的 synthetic marker 计数均 0。
- 配置 `.env`、bind proof、独占命名卷 proof 与原文精确一致；归档/元数据 0600，SHA256、BackupRecord 和 verified 时间有效。原容器 ID/StartedAt 保持不变，无隐式重建。
- 真实取消返回 Canceled 后容器已 unpause。Agent 受控重启时原归档单元被观察为 active，同一个 API job 最终 Succeeded，未创建替代归档任务。
- 匿名备份记录 401。测试临时应用、命名卷、保留配置/data 和自己的 HDD 归档已精确清理，最终无 wdv-backup 容器/卷；11 个核心容器健康，Agent/Maintenance/恢复 timer active。
- 该版本未实测强杀归档服务、真实损坏/共享资源/普通用户拒绝与前端；当时未实现应用策略/保留/恢复/下载。该轮可签收的是手动备份后端闭环，不是完整应用备份功能。

## 2026-10-13 应用策略、保留与前端验收

- `adf5068` 已覆盖发布并安装，部署单元最终 inactive/dead、Result=success、ExecMainStatus=0；随后提交仅增加验收脚本及文档，没有再次构建镜像。原生 `/api/v1/agents` 返回协议 1.14 和 applications.backup-retention，PostgreSQL consistency 非空列及 quiesced 默认已应用；生产管理员 OpenAPI 包含一致性/确认字段，没有 restore 入口。
- Release 构建 0 警告/0 错误，363 Unit + 62 Integration 项目测试通过；该 Integration 项目并不证明真实 PostgreSQL 行为。Python 隔离检查 Windows 29 通过/2 POSIX 跳过，Linux 31 项全部通过。
- 前端 43 项单元测试、TypeScript/Oxlint/ESLint 与生产构建通过；完整浏览器回归 84 项全部通过，新增应用备份专项 17 项。浏览器验收清单指导了手机弹窗高度、固定 footer、中文日期和校验按钮布局调整；已直接查看 320px/844px 高度深色与 1920px 浅色截图。浏览器使用 fixture，不能记为真实归档。
- 独立临时 `wdv-policy-ea67c7a450db` 真实验收：普通用户记录/策略/配置读取 403；未经确认启用策略返回 400；两次手动 live 归档、份数 1 清理只删除旧归档，保留最新记录，旧记录变为 Expired。确认后的分钟策略创建成功备份，备份完成后的清理投影正确；禁用及版本递增通过。清理保持归档历史，不删除审计。
- `wdv-backup-47ae2a14a397` 对配置/bind/独占卷和 SHA256 再次逐项核对，0600、原容器 ID/StartedAt、校验、取消后 unpause、Agent 重启接续原任务全部通过。存活归档服务记录 CPUQuotaPerSecUSec=500ms、MemoryMax=268435456、IOWeight=50、NoNewPrivileges=yes、ProtectSystem=strict、ProtectHome/PrivateTmp/PrivateDevices=yes、RestrictAddressFamilies=AF_UNIX；非 collect 后默认值。
- Synthetic Secret 在 PostgreSQL 任务及审计中的计数均 0。两套临时应用、命名卷、保留配置/data、各自 HDD 归档和临时用户均已清理；该轮已删除的成功归档记录也标为 Expired，失败/取消历史不伪造成成功。最终 11 个核心容器健康，Agent/Maintenance/恢复 timer active，普通 user 全量 sudo 仍禁用。
- 强杀/断电、真实共享资源/损坏/失效计划及每策略容量预警完整触发/恢复仍须补充；不将源码保护或隔离测试扩大为这些原生场景已经验收。
