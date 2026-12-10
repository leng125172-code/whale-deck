# 固定时间格式组件与参考对照

2026-12-10，本批推进ST-MACRO-03的日期依赖与C#运行组件，尚未接入正式宏链、API或Vue，不是时间宏完整验收。现有宏profile和上下文/扫描/时效摘要版本没有变更，在跑的7d34d56b安装包亦不含本组件。

## 来源与许可

固定SillyTavern提交`7e8663cd9c184a550b37238218bdd32c6efc68e9`的[lib.js](https://github.com/SillyTavern/SillyTavern/blob/7e8663cd9c184a550b37238218bdd32c6efc68e9/public/lib.js)导入Moment；[package-lock.json](https://github.com/SillyTavern/SillyTavern/blob/7e8663cd9c184a550b37238218bdd32c6efc68e9/package-lock.json)实际锁定2.30.1及npm档案SHA512完整性值。首次Python下载读取超时保留，后续完整档案重新读取并按原锁定SRI独立核验后才取文件，未使用不完整下载。

未修改的moment-with-locales.min.js为375055字节，SHA256为`69ad644b0ab4b3c39486a909655430e53a3436ef05b207b127e74da669d97325`，作为Infrastructure程序集内嵌资源；完整MIT许可1075字节，SHA256为`8f38f320bbf5eb84c08e08676f7ee1d2204ebe5797f6a090d077329cf212fca3`，与版本、SRI、来源和用途NOTICE一并复制到运行/发布输出。没有新增NuGet或网页依赖，运行不下载库或语言包。

## 当前组件

Application声明时间环境与格式接口，Infrastructure以已有固定Jint4.18.2执行该固定格式库。调用方提供一次捕获的时间、系统已知时区及语言；Jint的Date时钟固定为该次时间，时区按该次环境使用系统规则，独立引擎之间不共享可变Moment语言或时钟。

首批四个入口分别是Moment格式串、上游UTC整数偏移、两日期的带方向相对时间，以及规范化ISO时间距捕获时刻的无方向时长。首批最后一个只是idle_duration的格式依赖；后续C#历史选择及旧时间戳组件见下节。偏移保留Moment小于16按小时、其他整数按分钟的实际规则及大整数/无效日期结果，没有擅自限成常见UTC时区范围。输入只作为原始字符串参数进入固定函数，不作为JavaScript源码执行。

库仅解析一次固定源并复用不可变语法树，每个环境新建引擎。引擎有128MiB内存、两百万语句、两秒执行、25ms正则和取消约束，单个参数/输出沿用16MiB字节边界。无CLR暴露、用户代码求值、模块加载、文件或网络接口。未知时区和不合法语言形状明确拒绝，区域语言使用实际库已有语言与英文回退。

## 实际验证与边界

`verify_time_formatting_upstream.mjs`先核对固定macros.js、utils.js及Moment字节摘要，再提取并实际执行六个参考函数：evaluateMacros、getTimeDiffMacro、getTimeSinceLastMessage、timestampToMoment、parseTimestamp及escapeRegex。固定Date时钟和真实Node时区后生成、再次只读核对14组环境、1148条结果。覆盖闰日、日期跨日/跨年、纽约与柏林夏令时、Lord Howe半小时变化、Apia日期变更、Kathmandu四十五分钟偏移、多种格式token/语言/回退、相对时间阈值、UTC偏移15与16、超大偏移、无效日期与ISO时长。普通Moment格式库在Node与C#所有的Jint两个实际运行时之间作独立对照，未使用模拟日期服务替代。

Infrastructure完整构建零警告/错误通过。最终TavernTimeFormattingTests九项全通过、零跳过，包含1148逐条结果、独立引擎时区/语言/捕获时钟保持、字面文本不求值、取消、输入界限、非法环境，以及实际程序集资源/复制后的完整MIT许可和NOTICE核对。该结果不是PostgreSQL、真实身份或已安装产品业务验收。

下一步仍须完成并核对通用非ISO日期容错行为、持久化历史send_date与idle_duration组件接入，接入统一有序宏链及上下文/关键词/正则/时效处理，捕获和复用操作时间、语言/时区入口、分页快照与来源变化保护、版本摘要、Vue说明和真实安装态；随后才具备时间宏端到端验收条件。任意嵌套、变量、实验宏引擎和完整生成继续按原清单实施，ST-MACRO-03不签收。

## 12月11日：C# idle选择与旧时间戳组件

新增TavernIdleTimeMacro按固定getTimeSinceLastMessage顺序处理持久化JSON时间值：从尾部跳过系统消息，越过一条非系统消息后选用户消息；不把简单的最后消息时间当作idle。选中后缺失/假值直接保留参考的英文just now，不擅自继续找更早日期。支持数字/数字字符串Unix毫秒、严格ISO、旧英文十二小时格式及三种SillyTavern人类可读时间格式，毫秒左补零、时区/语言及无效结果按原函数保留。

JS真值、数字正则之前的ToString、数组和对象转换、最大Date范围及替换回调异常分别处理。数值越界或不支持值造成的参考回调错误返回“未解析”，不伪造成空串/零时长；无效日期仍产生实际Moment无效日期文本。转换由固定Jint原生值操作与Moment完成，选择及规范化顺序由C#掌握，日期数据始终是原始JSON/字符串参数，不执行上传代码。

首轮312条实际参考对照通过；扩充数组/对象转换后，一项测试报Jint值转换异常，原失败日志和TRX保留。补齐原数字正则的JS转换顺序、单元素/嵌套数组数字及不可转换值的未解析结果，完整372条对照随后通过。没有删除负例或修改期望迎合C#。六组环境仍由同一六参考函数实际生成，连同前批1148条再次只读核对通过。

最终同一源树的WorldSelection、时间格式、idle和权限快照50项.NET检查全部通过、零跳过，含全部19项选择检查、9项时间格式、2项idle及20项权限快照。并发测试修订和权限快照QA原因另见[采购管理实装记录](MANAGED_APPLICATION_PARENT.md)。这些是组件证据，未通过普通宏profile/API/Vue或真实生成调用，尚未接持久化历史读取和同一次操作/分页的时间快照。ST-MACRO-03继续实现中。

先行7c312a9c自己的准确CI已全13作业、六原始924独立通过；它不包含本节新增idle组件，不能借作本节CI或实装通过。


## 12月11日：持久化历史时间快照

`TavernContextSource.IdleTime`现在由真实仓储读取，未捕获的null与已捕获但无合格消息的Empty明确区分。仓储在原RepeatableRead事务内按完整非删除历史计算选择；显式排除只影响提示词历史，不影响idle选择，系统消息按已保存JSON真值跳过，未完成swipe也不擅自跳过。越过最后一条非系统消息后，选择之前的用户消息，不能简化为最后用户或最后消息。

有界历史扫描只保留选中ID，随后按owner/conversation/message三重范围查询该行的send_date。SQL在传输前检查UTF-8字节预算，不载入其他行的完整归档或候选正文；选中时间计入原16MiB上下文总预算。超大元数据明确拒绝，不以截断/空值代替；未选中的超大旧元数据不会进入此查询。没有数据库结构变化，真实迁移后模型无待迁移变化。

持久化适配沿用已有JSONL导出的规范时间：本地消息及原始缺失/JSON null的send_date使用行CreatedAtUtc的原O格式，false、0、空串、数组/对象和旧字符串保留原类型/内容。此处是既有规范档案表示；直接输入参考组件的缺失/假值仍返回just now，没有改变原372条期望。导出再导入以及分支保留规范时间；复制本地消息采用既有复制创建时间，未修改复制或导出行为。

快照通过与原历史列表共用的规范化入口计算idle。372条实际参考结果同时验证列表和快照入口。新增真实PostgreSQL检查覆盖16种时间值×两种尾消息、系统真值/排除/未完成swipe、跨owner和旧版本拒绝、只读导出与审计不变、32组重导入、Empty、本地复制及分支。命令拦截只作为QA交错点：在真实读取历史后、读取时间前，通过另一连接调用产品CopyAsync并完成提交；原读取仍见旧版本和旧时间，新读取拒绝旧版本并见新副本。另在隔离数据库注入超大旧元数据，验证未选中行不影响读取、选中UTF-8越界拒绝、修复后恢复及取消。

首次构建由测试常量数组触发CA1861，改为静态只读字段；首轮专项12通过/1失败由新增JSONL样本漏chat_metadata头导致，原日志/TRX保留，补齐符合既有契约的样本后14项全部通过。最终完整Tavern原生回归324/324、零跳过、50.6245秒；1796个源码文件前后摘要一致，固定digest PostgreSQL以network none/Unix socket/tmpfs隔离运行，容器移除后独立清理遗留socket并复核。最终TRX SHA256：`a726649ea1d945662a1025919ea53d35a08adab34b0bafe5e24564bbaa576594`。

时效准备校验序列化整个来源，新快照改变其来源契约，因此摘要前缀从WorldTimedContext.v3升至v4，并验证null/Empty/消息ID/时间变化均区分。正式宏profile及明确字段构造的Context.v10/WorldScan.v7保持；本批尚未让正式宏输出时间。操作时间/语言时区入口、统一宏链、关键词/正则/时效求值、分页复用与来源变化保护、Vue和真实安装态仍需实现。ST-MACRO-03未签收，不转记当前7d34d56b采购验收机已含本改动。

先行idle组件提交6e7006cf的[准确CI](https://github.com/leng125172-code/whale-deck/actions/runs/48592883297)首次尝试13作业全部成功，六份原始浏览器日志924项已独立核对提交号、终态、各分片数量及摘要；本节新增仓储快照须由其自己的提交和CI继续验证。


## 12月11日：统一宏链时间遍与真实CI冷初始化故障

统一C#展开器新增显式冻结formatter入口。时间、日期、星期、ISO时间/日期、datetimeformat、idle_duration、UTC偏移和timeDiff按固定参考顺序位于身份/历史/反转/注释之后、随机/固定选择之前；不在每个宏内部读取新时钟。时间值沿用同一替换计数、累计128MiB工作/16MiB输出、取消和调用方检查，支持正则转义后处理；未知语法、缺操作formatter、未捕获idle历史和参考不支持值继续保留未解析。当前只有显式传入formatter的内部链启用，正式profile仍是identity-history-text-choice-v1；服务、HTTP和Vue尚未默认启用，不能把本节记作时间宏端到端完成。

新增verify_time_macro_chain_upstream.mjs核对固定源和Moment/seedrandom字节，实际执行17个固定参考函数，覆盖八组时间/语言/时区、125种组合，共1000条结果。包括40种日期输入（含非ISO）、语法大小写/空格/跨行/畸形边界、格式串、UTC特殊偏移、idle各JSON类型/系统历史、身份及历史插入时间、嵌套timeDiff、随机与pick顺序、正则转义。首次对照68处不一致都保留在原失败日志/TRX；短数字日期、带注释/空白的本地日期和GMT+HHMM解析修后1000条全部通过，没有删反例或修改期望。原1148格式与372 idle对照同轮保持通过；其他原生Date非标准拼法仍需继续扩展核对，不能据这40种输入声称任意运行时的日期容错已穷尽。

先行[836886f7 CI](https://github.com/leng125172-code/whale-deck/actions/runs/48600071648)及[96d44bfb CI](https://github.com/leng125172-code/whale-deck/actions/runs/48600752584)均真实失败：各13作业中后端失败，其余12成功、六份原始浏览器924通过。前者两项、后者一项时间测试在固定Moment库初始化时触发RegexMatchTimeoutException，两个原始后端日志、六分片摘要和失败终态已独立保留，没有重跑覆盖。

按NuGet实际SourceLink提交3670c1bd核对[Jint固定实现](https://github.com/sebastienros/jint/blob/3670c1bdad156f150bee7f1b397c6e02a1927e70/Jint/Native/RegExp/RegExpConstructor.cs)：自定义正则编译也使用该正则的超时。修复串行固定库的冷AST/正则实例化，仅在输入尚未进入前对固定库装载的RegexMatchTimeoutException有限重试，最多三次，共享两秒执行和128MiB分配预算；每条正则仍25ms，普通调用没有失败重试。固定嵌入源的静态准备仍共享一次并位于引擎执行计时之外，与原PrepareScript边界一致；没有修改Jint包或使用私有反射接口。

专项13项通过后新增四引擎并发隔离检查。最终完整Tavern原生327/327、零跳过、49.0625秒，1799源码文件前后摘要一致，临时固定digest PostgreSQL/network none及socket均在独立确认停止后清理。最终TRX SHA256：`802f52e474730ee57c90d7f3c70609701adcae95a0ec178e54f70149a0757493`。额外冷启动夹具首次漏复制Jint依赖，原失败保留；补齐夹具依赖后，以三个真正全新进程分别限定两个CPU、同时创建四引擎，最终12引擎/96次格式检查全部通过，实际加载程序集摘要与本批构建一致。该压力证据不替代本批准确CI，后续须继续核对其终态。

下一步接服务端操作时间/浏览器语言与时区入口、统一上下文/关键词/正则/递归时效、分页复用及来源变化拒绝，升级正式profile与各摘要、Vue和准确新包实装；完整生成与原清单继续。ST-MACRO-03、完整P4及master不签收，7d34d56b已验采购/干净安装证据不借给本批代码。
