# 作者注释：固定规则与接入验收

## 2026-12-11：C#规则组件

本批仅交付有界、尝试内的规则组件，不把它记为作者注释完整功能。私有默认配置、聊天及角色配置的持久保存、真实一致快照、HTTP/Vue、模型请求和安装态仍待接入；ST-PROMPT-10保持实现中。

参考固定[SillyTavern 7e8663cd 的 authors-note.js](https://github.com/SillyTavern/SillyTavern/blob/7e8663cd9c184a550b37238218bdd32c6efc68e9/public/scripts/authors-note.js)与[public/script.js](https://github.com/SillyTavern/SillyTavern/blob/7e8663cd9c184a550b37238218bdd32c6efc68e9/public/script.js)。文件SHA256分别为`6a7bf7bd185a4881a847350acf25861a44df24c528e746652bdb8a7150e5144b`和`955c603d0bad84bac5a716f0818d85c2543e44d4c43878e0d63ef1e55ca91855`；另核对作者注释文件Git blob `0ef3d03d783d3452f1a2d288fac10ebf9178cbad`与固定提交API一致。

`TavernAuthorNoteRules`以明确类型解析逐字段null默认值，空字符串及数字0不回退。位置采用固定参考的场景后0、聊天深度1、场景前2，消息角色system/user/assistant为0/1/2；默认频率1、聊天深度4、system。频率基于完整未删除用户消息数量，包含被排除及system标记的用户消息，不能误用已经裁剪的提示词历史。频率1在零用户消息时仍到期；频率0或其余频率下没有用户消息时禁用。其余频率分别按尚未达到的差值或余数计算下次注入，未到期保留空注入。没有聊天时返回不更新指令，不复用旧注入。

角色作者注释支持禁用、替换、前置和后置，群聊无选定角色时不采用该覆盖；换行、显式空值和宏原文均保留。Persona顶部/底部描述只在频率到期时拼接，包括主体为空的情况。世界书可添加作者注释的资格与扫描开关、文本是否为空分开表达，避免空主体误禁用后续世界书/Persona注入。本组件不求值宏、不读取新时钟、不修改输入、配置、历史或时效状态。后续调用方必须从已授权、同一事务的完整历史提供计数，并在实际派发/提交时重新核权。

类型配置限制频率/深度0–10000、位置/角色0–2；单段64KiB UTF-8、组合128KiB，拼接前计算字节。非法控制字符、破损代理项、非法计数及取消明确拒绝，不用截断、默认替代或放宽预算消除错误。此限制是产品有界输入契约，不声称支持任意畸形JavaScript配置值。

独立脚本`deploy/validation/verify_author_note_upstream.mjs`先核对上述两个完整源码摘要，再实际执行`loadSettings`、`setFloatingPrompt`和`addPersonaDescriptionExtensionPrompt`。1513条固定样本覆盖null/空/零逐字段默认、频率与余数、位置/深度/角色、角色覆盖、Persona组合、群聊/无聊天、Unicode和保留宏；生成fixture后重新执行三原函数核对全部结果，再由C#逐条对照。上游JS仅用于离线QA，不作为产品Node后端。

专项C#测试13通过、零跳过，含1513条对照及非法输入、取消、原对象保持、组合边界和超限前拒绝；实际TRX SHA256为`fecfce1b849507cba303204f362bed62b1e2e2a64de0f896fa4c74cbdcc53543`。脚本语法及no-undef检查通过。首次lint因Node全局process/console未声明产生3项错误，改为显式导入Node内置模块后通过；原结果保留于执行记录，没有关闭规则。SillyTavern AGPL完整许可与NOTICE已包含本次来源及修改说明。

本批尚无准确提交CI、六组件包或实装证明。正在运行的396f3e2e安装/业务来宾不包含本规则组件，不能转记为作者注释已安装。下一步接私有版本化配置、聊天导入/新建/分支的默认冻结与原字段保留、完整用户计数的一致读取、C#上下文/世界书/正则和模板顺序、Vue及真实权限/并发/撤权/恢复验收，最后接入持久生成链。全部59/272/6PET/16目标及实体工作站/master保持。


## 2026-12-11：3af9a434准确CI

[3af9a434的CI首次运行](https://github.com/leng125172-code/whale-deck/actions/runs/48648731447)13项全部成功。独立核对GitHub终态与各项相同提交/运行号，六份原始浏览器日志927通过；后端1186集成通过/23依赖跳过、6321单测通过。它证明已提交的规则组件和回归，尚不证明持久配置、HTTP/Vue、生成或作者注释安装态。396f3e2e来宾不含本规则；其时间宏QA卡片遗漏字段导致的前置失败另行保留和修复，[详见实装记录](TAVERN_TIME_FORMATTING.md#12月11日时间宏实装在导入前置失败及qa卡片修正)。
