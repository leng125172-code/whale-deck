# 浏览器测试如何分成六组

## 2026 年 12 月 22 日，按运行时间分组

六组仍然同时跑，每组一个 Playwright worker。先按文件用时从长到短排列，依次把文件交给累计时间最短的一组。用时相同按文件名排序，组间相同取编号小的组。每台机器都从同一提交读取清单，不需要联网获取历史数据。运行时直接传入这组文件，不再用 `--shard` 二次切分。

`deploy/ci/frontend-layout-suites.json` 的 `durationMs` 记录各文件的估计毫秒数。90 个文件取自 [6b1a2e37 的 CI 日志](https://github.com/leng125172-code/whale-deck/actions/runs/50988503378)。每项从开始计到下一项开始，最后一项计到汇总行，再按文件求和。当次最慢的浏览器步骤花了 26 分 18 秒。按新分组回算，最长约 20 分 35 秒。这个数字不含排队、依赖安装和构建时间，实际耗时以新 CI 为准。

新增测试文件时，在清单中填入正整数毫秒值。还没有日志时可参考同类文件，后续根据实测调整。运行 `python3 -IB deploy/ci/verify-frontend-layout-shards.py`，它先让 Playwright 不带文件筛选独立收集，再核对六组用例 ID 的并集、交集和原四条命令的覆盖范围。收集不会启动浏览器。

这次独立收集发现了原清单遗漏的 `purchase-download.spec.mjs`。现在共 91 个文件、1,395 个用例，六组分别为 235、216、229、250、220、245。采购单下载测试需要固定镜像，普通 CI 会收集并跳过这一项，按 1 秒估算。已在本机按[采购单恢复步骤](APPLICATION_ISOLATED_RESTORE.md)单独启用。测试模拟面板 API，使用真实归档执行试恢复，再由 Chrome 下载，交给另一个容器检查订单和工作簿。

### GitHub 实测

下表的浏览器用时取六组中执行测试步骤的最短和最长时间。整轮 CI 从工作流创建计到最终更新，包含排队和构建。三次均为 13 个任务全部成功。

| 提交 | 分组依据 | 最快组 | 最慢组 | 整轮 CI |
| --- | --- | ---: | ---: | ---: |
| [6b1a2e37](https://github.com/leng125172-code/whale-deck/actions/runs/50988503378) | 调整前 | 15 分 25 秒 | 26 分 18 秒 | 35 分 39 秒 |
| [41dd3b75](https://github.com/leng125172-code/whale-deck/actions/runs/50997419682) | 文件用时 | 19 分 32 秒 | 21 分 24 秒 | 32 分 57 秒 |
| [87098c46](https://github.com/leng125172-code/whale-deck/actions/runs/50999324679) | 文件用时 | 20 分 13 秒 | 20 分 52 秒 | 31 分 51 秒 |

后两次组间相差 112 秒和 39 秒。两次都使用 GitHub 托管机器，尚未测量自托管 Runner 的排队或运行时间。

## 2026 年 11 月的初始分组记录

2026-11-04。原产品28062da的CI41681017703已经五路completed/success；本改动用于后续CI，不取消、重发或替代该次回执，也不改变待发布的28062da产物。

## 完整范围保留

原frontend四条Playwright命令的41个文件固化在frontend-layout-baseline.json，原提交28062da和固定SHA256在离线测试及真实收集器中复核。新清单仍含全部41个文件且无重复，所有既有Node请求绑定/下载/上传观察器测试、三个实机脚本语法检查、lint/format/unit/build和固定Node24.15.0、pnpm12.10.1及frozen-lockfile安装门禁保留。

新frontend_checks执行上述检查和只收集覆盖核验；frontend_browser在6个独立runner中各自检出同一github.sha、安装锁定依赖、构建生产预览及Chromium系统依赖，再运行自己的1/6–6/6。每片仍保留原workers:1、fullyParallel:false，文件内不并发；这是Playwright的文件粒度分片语义，见[官方分片说明](https://playwright.dev/docs/test-sharding)。不共享runner的node_modules或未声明构建产物，不新增外部发布步骤。

运行器只允许web目录及http://127.0.0.1:5175生产预览，拒绝真实工作站地址、非法序号/参数、缺文件/重复/路径穿越清单；直接使用已锁定安装的项目Playwright Node CLI。依赖安装仍经过原Corepack固定版本/有界下载重试。测试本身不自动重试，并新增forbid-only防止只跑选中子集。

## 失败不能变成成功

matrix fail-fast:false使一片失败不会取消其它片的完整检查；未设置continue-on-error。单一required名称frontend保留为汇总job，通过always()等待frontend_checks和全部矩阵片，只在两者聚合结果都为success时通过。failure/cancelled/skipped/空值都失败；25种结果组合已实测。语义依据[GitHub矩阵](https://docs.github.com/en/actions/how-tos/write-workflows/choose-what-workflows-do/run-job-variations)及[needs/always工作流约束](https://docs.github.com/en/actions/reference/workflows-and-actions/workflow-syntax)。没有新增cancel-in-progress。

## 本批验证和准确边界

- 14项离线流程/覆盖测试通过：保留原41文件、25种汇总结果、六片不重不漏、非法清单/地址/序号拒绝、单次进程失败退出码及无自动重试等。
- 用项目实际已安装Playwright依赖完成原全集和六片的list-only收集：749项，分片127/138/125/112/130/117，重复0、缺失0，没有启动浏览器。另以原四命令的未转义过滤规则实际收集，逐ID与新全集/六片核对，原749、新749、新增0；并非只比较文件数量。
- YAML按拒绝重复键的解析器核对成功，Python警告即错误编译、shell语法及git diff通过。
- 初轮YAML构造出现重复runs-on，提交前修正并增加回归；首次本机Corepack缓存缺bin/pnpm.cjs导致收集失败，保留失败日志。运行器改为调用已安装的项目CLI，未改全局Corepack配置或降低CI依赖安装要求。

**这是CI改进候选；新的六片尚无远端执行成功终态或实测提速结论，749是收集数而非本轮浏览器通过数。** 本地另起的409项旧末组生产预览回归仍在运行，它使用测试接口，不是真实Authentik/文件HDD证据；当前产品部署及来源UI真实签收仍需独立完成。


## 实际六片CI通过（2026-11-04）

提交b6fe56457b2e609843d23110a1de341819939ac8的准确[ci.yml run41694926753](https://github.com/leng125172-code/whale-deck/actions/runs/41694926753)已12个job全部completed/success，包括frontend_checks、六个frontend-browser矩阵和单一frontend汇总。逐job logs REST原始内容核对六片127/138/125/112/130/117项，合计749通过、0跳过，与原全集/分片只收集逐ID证明一致；新流程已真实执行，前节候选时点原文保留。

本次旧frontend job起止4260秒（71分钟），新frontend_checks到最后frontend汇总的关键路径1018秒（16分58秒），含各自安装/排队等实际因素；这只有两次观测，不是长期性能或SLA承诺。主产品仍部署28062da，不为CI编排改动重发应用；真实来源UI验收另见[发布与整链](CONTAINER_ACL_RECOVERY_SOURCE_REAL_UI.md)。

首次仅按SHA查run误取同提交Dependabot的success回执，严格job集合验证立即拒绝，未用其签CI或发布；随后按workflow ci.yml定位上述正确12-job run。gh run view日志读取未取得摘要及部分REST EOF的失败均保留，只读补齐缺失片的日志后才核实749执行数。没有重跑已成功的浏览器用例来补日志，没有隐藏失败/跳过或改变门禁。这里的“完整”限定原四条命令的41个spec，没有将其它未纳入清单的spec冒称已覆盖。
