# P0-07 持久指标聚合验收

日期：2026-10-13。状态：指标子项已在运行时 **`3b5b3d9`** 覆盖部署、14 天回填与生产历史/权限/数据保留验收通过。Source 后续测试/证据提交不等于再次部署；不代表 P0-07 的所有告警或整个 P0–P5 已完成。

## 2026-12-07 工作站修复签收

工作站曾运行 `356ba6c1`。本轮初查记录到 Worker 连续 14,055 次健康检查失败，最近成功心跳为 12 月 6 日 00:19（北京时间）。PostgreSQL 以 `57014` 取消旧版聚合语句。同一时段新原始样本仍在写入，最新成功聚合停在 12 月 6 日 00:19。正式提交更新前，旧 Worker 已自行恢复心跳并追上回填游标。恢复发生在部署前，发布后的证据用于验证修复版和后续运行。

- **临界时段实库对照。** 旧 SQL 执行计划涉及 17 个分区。以 `db2c67c7` 的聚合查询在原故障小时实际进行只读复算，读取 1 个分区、产出 2,120 个聚合结果，用时 128.935 毫秒。旧计划仅作规划对照，没有在实机刻意重跑超时语句。
- **准确候选。** [CI 47854754009](https://github.com/leng125172-code/whale-deck/actions/runs/47854754009) 针对 `db2c67c7f6b5d2efb4a93981fcee4f6adeb305c9` 全 13 项通过。同提交在隔离 PostgreSQL 18 执行 1 项原生指标回归，覆盖旧迁移、加权、重启、迟到样本与写入并发。276 万条样本的 7 天冷查询耗时 15.338 秒，隔离数据库与容器清理完成。
- **标准部署。** 使用真实 Authentik 管理员登录，从 BFF 提交一次平台更新。Codex 会话仍为 `NoNewPrivs=1`，这次使用产品已有的管理员更新权限。收到任务回执后继续观察独立的维护单元，直至退出成功。Gateway、API、Worker、Agent、MaintenanceHost、Migrator 六个实装组件与 Gateway/API 的 HTTP 版本一致。开发空间选择性发布和会话两条迁移提交成功。11 个核心容器均健康，8 个数据库和身份依赖容器保持原实例。
- **升级连续性。** 在本机维护入口取得 732 次 HTTP 采样，包括 534 次 200、178 次预期身份认证 302、20 次预期维护页 503。无连接错误、429 或超过 3 秒的响应。维护监听激活时间和两份私有配置摘要一致。发布后，本机回环及当时在线的 `192.168.100.13` HTTP 入口均返回 200。
- **安装态结果。** Worker 连续两次心跳相隔 6 秒，回填游标到达当前小时，完成回执持续前进，只有当前未关闭分钟待聚合。新临时管理员通过 Authentik OIDC 登录并提交只读诊断，任务经过 Worker 与 Agent 后成功。原 `AttentionRequired` 退役任务的状态和阶段在数据库及 API 均保持，20,140 条故障小时原始样本、23 条退役工作流、66 份运行报告和 18 条导入记录原有字段的摘要一致。
- **首个完整小时。** 12 月 8 日 00:00:08（北京时间），新 Worker 已确认 23:00–00:00 的完整小时。生产 PostgreSQL 的 44,423 条原始样本对应 210 个聚合序列，逐序列的样本数一致，已关闭的分钟没有积压。
- **观察器修正。** 首版观察器把“发布后回填游标必须增加”作为通过条件。旧版本在发布前已追平，处于同一小时的有效回执会保持相同游标。保留该次误判及原观察，改为检查游标达到当前小时、持续心跳和完成回执，再对已安装版本执行只读复验。未重复发起部署。

私有证据位于 `deploy/artifacts/worker-rollup-dev-release-20JqgF/`。18 个验证文件逐项通过 SHA-256 核对，清单摘要为 `92737dd88124adad85c08cf0e6f3a8bbcb18862a7d4d80d862561399f91c8adf`。

## 实现范围

- 原始采样仍 6 秒，原始/聚合保留 14 天 UTC 日分区。
- `metric_rollups` 增加 nullable 统计、有效/观察/Idle/Warmup/Unavailable 计数、first/last 和对应时间、加权分子/分母；没有有效值保持 null。
- 父表 INSERT/UPDATE statement transition trigger 与样本同事务标记脏分钟；时间戳更新同时标记旧/新分钟，不采用每样本日志/业务 RPC。
- 固定 advisory transaction lock、同事务 receipt/有条件 revision ACK/游标保证重启接续与迟到重算；每轮最多两个脏小时+一个回填小时，单条语句 15 秒超时、锁 2 秒超时。整个 14 天逐小时回填，不反复全表扫；写入目标固定分区父表。
- 完整分钟和完整小时持久化，当前未结束小时不写最终小时聚合。磁盘延迟按同资源/设备/时间的完成 IOPS 加权，累计计数器历史取 last，不用平均数。
- 历史延迟点额外携带 `aggregationWeight`（匹配有效样本的完成 IOPS 总权重），前端跨磁盘合并用该权重，不用各盘平均 IOPS 造成不同有效样本数失真。缺失权重保持缺口，纯 Idle 为零权重；实时与旧后端仍兼容原 IOPS 对齐路径。
- 历史查询使用完成 receipt 且未脏的聚合；当前/脏/未回填区间才查询原始样本。实时 6 秒、1h 30 秒（121 点）、24h 300 秒（289 点）、7d 3600 秒（169 点）。前端仍据返回时间轴元数据绘图，不填假零。
- EF migration 先保留旧统计与全部原始数据，新增 metadata 直到回填前不作为已完成数据。手动 down/up 只移除无法用旧 schema 表达的派生小时/全空聚合，原始样本不变；不代表开发发布自动回滚。

## 自动化与真实验收

源码 `6c165e5` 及性能修复/负载测试源码再次本机 Release 构建 0 警告/0 错误；380 Unit 与 62 现有 Integration 通过，容量与指标两个原生 Fact 在本机显式跳过。前端 44 单元、类型检查、lint 与生产构建通过。新增跨盘有效采样权重/权重缺失测试。后续源码修改需重新验证，不能据此提前签收新运行时。

`NativeMetricAggregationTests` 已在真实 PostgreSQL 18 的 `wdv_metrics_<16hex>` 隔离库通过，两轮分别验证 `1b0303a` 与最终 `6c165e5`。从旧 migration 升级，验证旧值/原始数据保留、14 天边缘回填、上下文重启、小时/minute、首末时间、非有限值/空值/质量、完成 IOPS 加权和权重字段、累计计数器 last、当前部分时间桶、7d/24h 查询、派生 fixture 变更证明聚合读取、迟到脏桶原始回退/重算、质量更新、真实同一分钟并发提交发生在 ACK 前且未丢 revision、advisory 锁与手动 down/up。原生 Fact 未跳过，临时库/SDK 容器/凭据文件清理。测试数据是合成时间序列，但 SQL/迁移/并发来自真实 PostgreSQL，不伪称生产负载压测。

浏览器 `telemetry.spec.ts` 最终 7 项通过：320/1045/1440px 明暗主题、1h/24h/7d 切换、IOPS/延迟/总盘筛选、真实 6 秒前端刷新、迟到响应/失败/权限失效，截图检查无横向溢出。浏览器测试使用显式 fixture，仅证明界面，不证明生产 API；已独立查看手机暗色/桌面亮色截图。首轮脚本参数错误启动全套且测试浏览器未可用，全部启动失败，不计验收；修正为明确 Chrome 可执行文件及专用测试命令后 7 项通过。TypeScript 的 Object.hasOwn 目标库不兼容已改为 hasOwnProperty.call，不扩大编译目标来绕过。

远程命令 `python3 deploy/validation/validate_metric_aggregation_postgres.py`：限定随机自有库、固定 SDK image ID、public git archive 源码、非 root/只读/cap-drop/无 Docker/Agent Socket；凭据仅短时 0600 环境文件、不输出私有连接/SQL内容。临时 SDK 容器和数据库精确清理，不执行生产迁移。

生产发布前已只读抓取 13 天内、2 分钟前冻结窗口的 **4,133,024 条原始样本** 计数/摘要，保存在主机私有 `deploy/artifacts/metric-aggregation-6c165e5.before.json`（0600），第一轮发布后比对通过。派生聚合会合法重算，不能把旧 `row::text`（含新增列）的摘要当不变性断言。覆盖发布 job `7d0a5c6c-b098-424e-81b5-e9dfe3ffe559` 先完成调度，随后实际服务结束；调度成功不能独立证明更新完成。下面记录生产结果及失败继续点。

## 生产发布与已发现问题

### 最终生产签收

- 覆盖修复运行时 `3b5b3d9`，调度 job `ea416b17-aa52-49e2-be8b-e8a89c4724e4`；实际 update service inactive/dead、Result=success、ExecMainStatus=0。不进行自动 dev 回滚。
- 11 核心容器健康、Agent/Maintenance active、user 开发 sudo 按授权保留；无 native SDK 验收容器残留。Agent 协议仍 1.15，未增加 TCP/socket 挂载或扩大 Agent helper 权限。
- 14 天回填完成：336 个完成小时 receipt、8,413 条持久小时 rollup、`nextHour=2026-10-13T03:00:00Z`、`backfillComplete=true`；仍有当前未完成分钟 dirty 是正常采样，不算未处理历史。原始/rollup 的 UTC 日分区 14 天保留逻辑未更改。
- 再次冻结原始证据验证，4,133,024 条身份/数值/质量的计数/摘要相同，transition trigger 的 invoker/owner/statement-level 校验通过。
- `6af4f30` 验收脚本使用真实管理员 Cookie 和生产数据库：四窗口每个 30 series，78 个完成时间桶独立对照通过；当前桶/缺失/单位、物理设备筛选、无效输入 Problem Details 通过。请求耗时 live **0.069s**、1h **0.165s**、24h **3.120s**、7d **2.951s**，均低于 30 秒预算，不用此热/已回填结果代替上面的 276 万冷查询测试。
- 新增真实普通用户无管理员身份，历史读取 403；匿名 401；管理员正常读取。创建普通验证用户 job `38fc430c` 成功，wrapper 最后清理普通/管理员临时用户，凭据只进临时内存/一次性票据。GitHub TLS 瞬时失败后，仅本次 fetch 使用 HTTP/1.1 重试成功，没有更改系统代理/长期 Git 配置。
- 以下是第一轮问题与修复历史，不代表最终仍有 7d 503 或回填未完成。

### 第一轮问题与修复记录

- 第一轮覆盖已实际结束：`whaledeck-platform-update.service` inactive/dead、Result=success、ExecMainStatus=0；11 核心容器健康，Agent/Maintenance active，user sudo 授权保留。4,133,024 条冻结原始记录计数/摘要相同，transition trigger 的 invoker/owner/statement-level 验证通过。
- 后台进度从 16 增至 155 完成小时，仍处于空历史日期回填，`backfillComplete=false`。不能用 Native 边缘数据测试代替生产全部 14 天回填签收。
- 生产 Authentik Cookie 管理员通过 live/1h/24h 的 30 个真实 series/边界与独立数据库对照；7d 在未回填完时返回 **503**，本轮完整脚本失败，临时用户清理，不伪称全部历史通过。匿名读取 401。
- 修复 `fd77fa3`：把 missing buckets 合并成连续 range 后读原始数据，减少逐桶范围嵌套扫描；原始样本及 IOPS join 同时提供固定 UTC 起止，分区可以预裁剪。不减少 7d 时间范围/采样要求，不等待回填来掩盖问题。
- `06a9ce7` 新增隔离 PostgreSQL 2,764,800 条合成六日、多设备、多指标序列的冷 7d 查询；fixture 加载允许 3 分钟，但产品查询仍 30 秒超时、负载验收要求小于 25 秒。该轮 SDK 退出 0、清理通过，但 console normal 格式不满足旧 summary regex，不能确认执行/跳过计数，验收脚本失败，不计签收。
- `acb48fe` 已重跑完整原生迁移/并发/历史/负载测试并通过。TRX 的 total/executed/passed=1、未执行/失败=0，真实 result outcome=Passed；276 万条无 receipt 的冷 7d 查询 **12491ms**，唯一 benchmark 行从 TRX 提取；临时数据库/SDK/私有文件清理。该结果证明隔离数据库负载，不等同生产 413 万样本的查询耗时。源码 Release 仍 380 Unit/62 Integration（2 原生本机跳过）通过；性能修复尚须覆盖部署及生产完整历史复验。

GLM `glm-5.3-flash` 仅只读检查三份公开测试；GPT 负责实际架构、SQL/迁移、安全与复核。路由器记录输入 23359 Tokens（缓存 10624）、输出 673、37026ms，1 次成功/0 重试，费用未返回。
