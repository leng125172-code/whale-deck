# 开发空间测试证据解析

2026-11-09，P3-17 分项，代码 `b779c283`。Application 接收已打开的工件流和明确格式，支持 VSTest TRX 与 JUnit XML。读取上限为 16 MiB，同时限制 XML 深度和节点数，禁用 DTD 与外部实体。摘要提供原始工件 SHA256、用例计数和最多 100 个失败、错误或未知结果的序号。源码路径、测试名称、参数、错误文本、堆栈和 stdout/stderr 留在原始工件。

TRX 比对用例与受支持的汇总计数，拒绝重复执行 ID。JUnit 从实际用例计算结果，对嵌套套件逐级校对声明的计数。无法识别的结果或矛盾汇总标记为不一致，缺失、空、超限、不可读和无效工件各有状态。报告中的解析成功表示已读取用例事实，开发空间运行状态仍需另行绑定实际退出及调度记录。

## 实际产物

| 产物 | 解析结果 |
| --- | --- |
| WhaleDeck Release 全量单元测试 TRX，9,555,173 字节 | 6,180 通过，失败与跳过均为 0 |
| 独立 xUnit/VSTest 混合 TRX | 1 通过、1 失败、1 跳过 |
| Node 测试运行器 JUnit，含失败父套件 | 2 通过、1 失败、1 跳过，失败用例序号为 3 |
| WhaleDeck 定向 TRX | 6 通过 |

Node 的全局文本注释额外计入父套件。摘要使用 XML 实际用例和套件结构，因此不会重复计入父套件。22 项新增单元测试覆盖越界、未知和矛盾计数、嵌套、重复执行 ID、取消、外部实体拒绝及摘要隐私。实际工件由本地真实运行器生成，混合用例使用自有临时测试工程。

Release 默认集成 822 项通过，7 项按原生依赖条件跳过。8 项范围检查与 14 项前端 CI 合同通过。10 份本地私有证据位于 `deploy/artifacts/workspace-test-reports-b779c283`，清单 SHA256 为 `90f6914f50ce1627f38c83a3572c96f532783b79ba455c41b11629c1061c8a81`。

## 待接入

将解析结果绑定开发空间的 run、步骤和工件身份，再接持久化、覆盖率与脱敏诊断、授权下载和 Vue 报告页。工作站端到端验收应从同一隔离空间执行真实 C# 与 Node 任务，核对源码和环境版本、退出结果及下载报告。

## 多项目 TRX 的实测

2026-12-08，用固定 .NET SDK 10.0.402 和离线 xUnit 依赖运行包含两个 `net10.0` 测试项目的同一个解决方案。两个项目分别有 1 个、2 个用例，都实际执行成功。当前 Runner 使用的固定文件名 `trx;LogFileName=tests.trx` 最终只留下 1 个用例。用 `trx` 或 `trx;LogFilePrefix=tests` 各重跑一次，两份文件分别保留 1 个、2 个用例。改为预置一个失败用例后，实际测试退出码为 1，两份 TRX 合计 2 个通过、1 个失败。Microsoft 文档也记录了固定文件名在多目标框架下覆盖结果的行为。 [VSTest 的 dotnet test 文档](https://learn.microsoft.com/zh-cn/dotnet/core/tools/dotnet-test-vstest)

现有 TRX、JUnit、Cobertura 和 LCOV 解析专项共 38 项通过。多项目还需 Runner 封存同次运行的完整有界工件集，Worker 核验、解析后持久化，Vue 与桌面报告读回覆盖所有项目。14 个私有证据文件位于 `deploy/artifacts/development-workspace-multi-trx-baseline.4uhdpghh/`，清单 SHA-256 为 `4010355f90a930f84b1d67b53196c0079fd00bc2fc0a6cf7631155fce62a06fc`。

### 多项目签名采集与持久化

2026-12-08，`16a8e03f` 通过 Agent 1.84 协商多项目采集能力。新任务将固定测试命令写进运行快照，VSTest 按前缀生成独立 TRX，项目和目标框架按顺序执行。宿主将固定输出槽内最多 64 份 TRX 按确定顺序封存为一个有界工件，16 MiB 上限包括封装开销。Worker 复用原有签名下载、摘要验证、透明的解析状态与报告提交后的退役流程。原单份 TRX 和旧运行快照仍可读取。[VSTest 日志文件命名](https://github.com/microsoft/vstest/blob/main/docs/commandline.md#loggers-data-collection-and-results)

真实签名 KVM 在 IDE 和两路预览仍在线时运行包含两个 .NET 测试项目的解决方案。正例返回 2 通过，预置失败组返回 1 通过、1 失败。两组都经签名 Agent 完整读回，原始包与宿主回执 SHA-256 一致。重复退役幂等，退役后的读取被拒绝。Chrome、签名调试、两次 Node.js 报告和重建 IDE 的整套 13 项回归通过。首轮夹具在正例退役后仍尝试读取旧的单份 XML，复验更新了断言并保留失败日志。

独立 PostgreSQL 18.6 回归执行 1 项并通过，125 个阶段包含真实 HTTP 入队、汇总持久化、授权下载、撤权和工件退役。该持久化回归使用双 TRX 测试工件。首轮回归误把有全局报告权限的管理员当成拒绝用例，复验改用已撤去分组授权的开发者。另通过 6,281 项后端单测和 33 项隔离宿主专项检查。23 个私有文件位于 `deploy/artifacts/development-multi-trx-16a8e03f.pcyy7i8r/`，清单 SHA-256 为 `e64251de0e2df05db38bfb97a8faae0dc4314929a80fd748f46aadaa88c8c47d`。

`e2e7f3dd` 修正宿主标准发布的文件归属。使用普通工作站账号按同一标准脚本生成 Agent、MaintenanceHost 和固定 umoci，708 个文件的校验和全部通过，两个实际程序报告的源码提交一致。初次普通账号构建产物的两个 `appsettings.json` 归容器 root 持有，导致发布脚本在生成校验清单时退出。修复后的标准流程直接完成产物生成与复核。多项目报告仍待物理工作站安装态验收。


## 多项目报告版本的工作站更新

2026-12-08，工作站运行检出从 `e211fafb` 快进到 `e2e7f3dd`，本次 [同提交 CI](https://github.com/leng125172-code/whale-deck/actions/runs/47895676220) 的 13 项全部通过。使用临时 Authentik 管理员登录，由已安装的平台维护页对应的 BFF 提交一次更新。任务完成后继续等到更新单元退出，维护入口回到 `Ready/healthy`。已复核六个组件均来自该提交、11 个核心容器健康、Worker 心跳和指标推进、8 个依赖容器及已有数据保留。临时 Authentik 管理员已移除。

维护窗口 616 个 HTTP 样本包含 444 个 200、148 个预期登录重定向和 24 个维护 503，零连接错误，零超过 3 秒。14 份私有证据位于 `deploy/artifacts/development-workspace-installed-e2e7f3dd.c6Mjjup7`，清单 SHA256 为 `62ce7d7ee7e0db0986286968530dfa383ad53a33a77c1df4ae2bdafd599341a8`。工作站 HTTPS IDE 与页面内多项目报告的交互验收仍待进行。

## Python 测试与覆盖率

`09b8a771` 通过 Agent 1.92 协商 Python 测试。请求使用固定 pytest 参数，按工作空间根目录发现测试，复用共享任务预算及签名工件读取与退役。JUnit 和单份 Cobertura 共用已有有界收集包，报告显示行与分支计数，并可导出固定任务的复现脚本。镜像以 CPython 3.13.18、pytest 9.2.0、pytest-cov 7.1.0 和 coverage.py 7.18.0 构建，两个无缓存 OCI 构建和正式构建脚本生成相同字节。 [固定镜像与登记说明](../../runtime-images/python-test/README.md)

真实签名 KVM 启动固定镜像，执行正例 2 通过以及预置反例 1 通过、1 失败。两次各采集真实 JUnit 与 Cobertura，行覆盖均为 11/11，分支均为 2/2。关机后独立读回启动快照、终态、工件退役和原始 XML，重新构造收集包并匹配两次报告摘要。首次隔离客户端构建重复声明取消令牌，修正夹具后复验。标准宿主包两组件同源，包含固定解包工具的 708 个文件摘要一致。

真实 PostgreSQL/HTTP 回归记录 149 个阶段标记，其中 136 个不同，核对旧 Agent 拒绝 Python 入队、授权报告、撤权和工件退役。直接执行真实持久化报告中导出的同一份脚本，两轮复现出相同测试统计和 2/2 分支。Chrome 三场景通过，包含 Python 选项与提交请求。6,294 项 .NET 单测通过。桌面扩展 `0fce2908` 的 0.7.0 VSIX 两次打包一致，在独立 VS Code 配置安装后核对已安装版本与源文件。VSIX SHA-256 为 `d1e817c811ef6cd855378ff7673326b2cee6b2e6866c6c535c687d24a44e7949`。

38 份私有证据位于 `deploy/artifacts/development-workspace-python-09b8a771.FjkcMCyH`，含 OCI 镜像和 VSIX。清单 SHA-256 为 `d4b9f302eb960a7a9abc4a1e677c7579247174eb0278b9bb428d9f32e62ea587`。工作站当前缺少 `python` 运行时登记，待按发布顺序启用镜像并验收已安装平台和桌面入口。

### 运行时安装与隔离验收

`22b94008` 增加管理员安装命令。它复用现有宿主镜像导入器校验固定 OCI 摘要，并生成属主为 root、权限为 `0600` 的可选 Python 策略文件。隔离 KVM 验证损坏的 OCI 包被拒绝且没有生成策略，成功导入后重复运行命中缓存，冲突策略和既有主策略都保留。关闭来宾后独立读取策略及七项检查结果。签名 Agent 随后运行真实 pytest，正例两项通过，反例一项通过、一项失败，两次行覆盖为 11/11、分支为 2/2。

本机使用隔离配置运行 Docker Compose，核对 API 和 Worker 收到相同的版本与镜像摘要，并验证主策略覆盖可选文件。六份私有证据位于 `deploy/artifacts/development-workspace-python-install-22b94008.qXemDeMa`，清单 SHA-256 为 `aa2c019eb6117844893fe415e4106cfa242adf3273d08e8adde97b846f6a81d2`。工作站登记和标准更新仍待执行。 [安装命令](../../deploy/runtime-images/python-test/README.md)

### Python 异常位置验收

`d43e07b5` 在 Agent 1.93 协商后，为签名 pytest 命令加入 `--tb=native`。摘要保留已验证的空间内 Python 源文件和行号，最多 8 条。Agent 1.92 仍使用原 pytest 命令。任务复现脚本使用同一份冻结参数。真实 PostgreSQL 与 HTTP 在 150 个阶段标记中验证报告 JSON、Markdown、权限以及复现脚本。三项 Chrome 报告回归和 6,296 项 .NET 单测通过。缺少宿主特权的独立 Python 单测本轮执行 20 项、跳过 10 项。

用同一提交的宿主包启动签名 KVM。正例 2 项通过、异常位置为空。反例一项通过、一项失败，位置为 `test_calculator.py:12`，结构化诊断中没有原异常文本。关机后重组两份 JUnit/Cobertura 收集包，独立核对摘要、源码指纹和退役回执。两次均为行覆盖 11/11、分支覆盖 2/2。24 份私有证据位于 `deploy/artifacts/development-workspace-python-stack-d43e07b5.uo3CuI59`，清单 SHA-256 为 `92a418406e9d1b81b609ecf87c506137e142b8b043eaa812e626b5ccd44a8f46`。工作站真实 Authentik 及安装态验收待随候选发布执行。
