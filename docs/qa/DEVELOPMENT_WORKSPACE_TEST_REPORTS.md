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
