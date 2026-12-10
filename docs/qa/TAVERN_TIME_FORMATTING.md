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
