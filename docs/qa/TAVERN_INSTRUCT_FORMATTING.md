# Instruct序列与停止字符串：固定来源及C#实现

## 2026-12-11：格式组件

固定参考[SillyTavern instruct-mode.js](https://github.com/SillyTavern/SillyTavern/blob/7e8663cd9c184a550b37238218bdd32c6efc68e9/public/scripts/instruct-mode.js)及[openai.js](https://github.com/SillyTavern/SillyTavern/blob/7e8663cd9c184a550b37238218bdd32c6efc68e9/public/scripts/openai.js)。完整源码SHA256分别为`f54feef66a7b9e5b62878ab0189aefa60f8f8e178d2faa338501b4bb3228baae`和`0b77c30282825540265d5a09e681e5ccacf6760b05111ec880ffe237a9250604`；原始下载字节又与固定提交GitHub内容API逐字节比较，Git blob分别为`cd248fa91af293d06ae2b3684a1b91be51d5abcc`和`bab82eec57e0927b809b0571534e96f1b13360e1`。完整AGPL许可及修改说明随既有SillyTavern许可证目录交付。

新增Application内TavernInstructSettings/Context/Names和尝试内TavernInstructFormatter。消息包装区分user/assistant/narrator、首/末输入与输出序列、系统同用户开关、独立前后缀、是否换行、宏开关及none/force/always名字策略。force在普通消息和示例中的行为并不完全相同，按实际函数保留；群聊及强制头像的名字条件独立处理。序列宏由同一次已授权编排的调用方提供，消息正文不被再次求值，不创建新时钟或浏览器权威上下文。

Story字符串只有在非历史插入位置才套prefix/suffix，且原函数即使关闭序列宏开关，仍展开Story前后缀；prefix中的name替换为System，suffix保持原行为。继续/静默/quiet-to-loud/代写的最终引导选择、Mistral末序列名字前空白、预填是否保留前导空白及ECMAScript trim规则均分别处理。已废弃的系统字符串格式函数只原样返回字符串或空值，不冒称额外提示词能力。

示例对话执行固定parseExampleIntoIndividual的说话者切换逻辑，包括跳过首行、相同说话者类别连续合并、群聊名字和CR清理；无可解析消息或skip_examples时保留原块回退。示例空suffix仅在宏开关开启时自动补换行，与消息包装区别保留。停止字符串先合并/按换行拆分/去重/去纯空白，再按开关加换行和展开宏；展开后的相同结果以及Context分隔串与前面结果的重复不会再次去重。纯文本值没有变成代码执行入口。

固定离线oracle `deploy/validation/verify_instruct_upstream.mjs`检查两份完整源码SHA，再实际抽取六个格式/停止函数及parseExampleIntoIndividual执行。1502条对照覆盖名字三策略、换行/宏开关、系统同用户、群聊、首末序列、八种静默/代写组合、四位置Story、停止开关/预设、示例回退和群聊切换、Unicode空白、大小写及JavaScript替换字符串的特殊美元符号。fixture SHA256 `d5fb5216d4da8076837afb35ec3d27ace0759012223b5a022b0239f5298cd1b6`，生成后再次独立执行原函数逐条比较一致。oracle仅为离线QA；宏替换回调使用明确的确定性身份替换夹具，完整宏引擎和实际生成接入另行验收。

首个正确构建后的专项5/5、零跳过通过，包含1502逐条对照、非法设置/Unicode/数量、UTF-8输入及输出、取消、实际晚到回调拒绝、组名快照及四个独立并发实例，TRX SHA256 `3a66aa316122871308260b1c6642431b04c19ccf51cc14b99cbb28ae56a71302`；1842源码/资源及五个程序集运行前后保持。首次构建仅因测试常量数组CA1861失败，修为单条断言后0警告/0错误，未启动失败构建的旧程序集检查。独立oracle语法/no-undef/no-unreachable检查通过。

配置持久化、预设/自动匹配、Context/Story String模板渲染、Vue配置、真正Text/Chat两种模型请求、历史裁剪与token/停止串派发和安装态仍未完成。本组件不代替ST-PROMPT-06..09或ST-CTX-01..10完整验收；相关条目继续逐项实现，全部59/272/6PET/16、在线/实际无VNIC离线、实体机及最终master目标保持。

## 替换分配与多行扫描边界

初始384项真实PG Tavern回归通过，TRX SHA256为`c875db4c6c36b934a631dbc8ce288ba793ae1c45c575699740afb864147037ea`；1842源码/资源、五程序集及四份NOTICE保持，临时依赖独立清理。随后代码复核发现特殊替换字符串的原文后缀片段会在总预算检查之前分配。新增实际线程分配量拒绝测试，修前单项确实失败：拒绝前分配268622960字节，超过128MiB工作预算。原源码/程序集摘要、日志与失败TRX均保留，TRX SHA256为`940ff607acdf088e71fc4c3f0d8981d59c5c03ce6eb0943c136b15bbc29ba3b1`；不是仅凭静态推测记作已复现。

候选改为逐段ReadOnlySpan计数后追加StringBuilder，不先实体化重复的原文前后缀；无匹配时直接保留原字符串，扫描循环检查取消/期限。示例解析改为逐行span和原文区间，保留相同类别合并及群名切换，不创建与换行数成正比的数组。补4MiB空行示例原样回退且线程分配小于8MiB的实际检查。字符串数组逐项保留前也检查累计输出字节，正文、宏、输入和原对象不改写。

运行时边界为单字段64KiB、整体配置序列化128KiB、名字4KiB及最多256群名、4096示例块、每块最多10000解析消息/最多20000输出项、总输出16MiB、累计工作128MiB、同次两秒与取消。非法Unicode、输入/组合/替换放大、无效回调和晚到成功均明确拒绝；不截断、不返回部分结果、不通过执行不可信脚本实现格式。修正候选的1502对照及七项专项已初验通过，最终保留预算累积检查后的完整回归继续；不提前记新版本CI/包/实装通过。

最终保留累计输出守卫的准确候选已完成完整双CPU Tavern真实依赖回归386/386、零跳过、约76.7秒，包含七项Instruct专项和1502条实际原函数对照。TRX SHA256 `b8876185f8ff114d623035c1f03ff7792c1971e4e5d05f1b8ed22d5ff3492d17`；1842源码/资源及五程序集前后保持，四份NOTICE与源一致，network-none固定镜像PostgreSQL及本任务socket已确认清理。原分配拒绝输入/断言保持，新候选在128MiB分配断言内拒绝；4MiB空行示例完整原样回退并通过小于8MiB分配断言，未增加预算。最终构建0警告/0错误，10项范围检查通过；完整整集成继续。

同一最终源码/程序集再执行双CPU完整整集成：1245项中1212通过、33外部依赖跳过、零失败（约114.2秒），TRX SHA256 `aaf242d391ad12e72d0cc6c5484fedc75c6ab273def72c179481fb575ead08b3`。1842源码/资源及五程序集运行前后保持；33跳过不记作真实依赖通过，386原生回归另有准确证据。当前无前端改动，不新增页面完成声明；前节c43a81bd准确CI13项及947原始浏览器只属于其提交，本批自己的准确CI/包/安装态继续。

## 6b2974fc 准确 CI 终态

固定产品提交 `6b2974fc95eb4d30079c0f4cb893f6043e458145` 的 CI `48686131533`，首次 attempt 全部 **13/13** 作业成功。六个浏览器分片原始日志分别 152、171、182、139、130、173，通过合计 **947**；backend 原日志核对 **1212 集成通过、33 依赖跳过、6321 单测通过**，日志 SHA256 `26cee138ff864240301979a07ae6d17dd0c545ab8801ab1d54db1b8e1940a79f`。原 watcher 已自然结束，没有重启或 rerun。该证据只属于 6b2974fc，不覆盖后续 Story 实现、配置或实装；包与安装态仍待其准确版本验收。
