# Quick Persona 固定源码审计

对应 `ST-ADDON-22`。2026-12-09 完成固定源码、许可文件和依赖核对；原生功能尚未实现，未执行上游脚本，也没有安装或运行验收。本记录不把扩展目录、清单或上游代码存在算成功能通过。

## 固定输入

仓库为 [SillyTavern/Extension-QuickPersona](https://github.com/SillyTavern/Extension-QuickPersona/tree/5509fb6bee903c833683cb860fbf437d4479b1cb)，提交 `5509fb6bee903c833683cb860fbf437d4479b1cb`，manifest 版本 `1.0.0`。README 指定 SillyTavern 1.11.3 及以上；清单只指定 JS/CSS 入口，requires/optional 数组为空。Git 树实际只有下列五个文件，没有独立服务或包管理器清单。空依赖数组不表示不依赖核心 Persona。

| 文件 | 字节数 | SHA-256 |
| --- | ---: | --- |
| LICENSE | 34523 | `8486a10c4393cee1c25392769ddd3b2d6c242d6ec7928e1414efff7dfb2f07ef` |
| README.md | 294 | `3eb2a8612de702dcfff937e43a7ed087cf94bd110492873c4bb1103aee3f69ee` |
| index.js | 4109 | `156c7516e0b0ffcac3f913d908404b229a850d5eec6057caf0aebbb4b24c3a9c` |
| manifest.json | 301 | `5961678e55d36ceffa853b87d4f002a42e0b36db20454bbf2b085d4d97feb6f5` |
| style.css | 1720 | `9a757ff716ee6610acd1c44c592cfaebf418b6584c6ef520379a3fb55e94df2a` |

固定 [LICENSE](https://github.com/SillyTavern/Extension-QuickPersona/blob/5509fb6bee903c833683cb860fbf437d4479b1cb/LICENSE) 为 GNU AGPL Version 3，GitHub 元数据标识 AGPL-3.0。本次没有将其 JS/CSS 或素材复制进产品；后续若引入上游代码，须在实际分发记录中处理相应许可和源代码要求。

## 行为和依赖

[入口](https://github.com/SillyTavern/Extension-QuickPersona/blob/5509fb6bee903c833683cb860fbf437d4479b1cb/index.js) 在聊天输入区增加头像选择浮层，标识当前和默认 Persona，使用名称及管理标题作提示，选择后调用核心 Persona 切换。依赖核心头像列表/缩略图、Persona 状态、聊天/设置事件，以及 jQuery、Popper 和全局动画时长；没有在入口中声明单独的模型服务或凭据。

默认占位图引用核心的 `img/ai4.png`，不在本扩展五文件中；原生迁移使用已有组件或已授权素材，不随本次审计复制该图片。

浮层打开需要异步读取列表，关闭会销毁实例。原生迁移要单独覆盖读取中关闭、重复点击、销毁及晚到回调；键盘和焦点行为不能只根据入口的 click 绑定推定通过。manifest 的 auto_update 标记也不替代 Whale Deck 的固定版本和更新验收。

## 原生迁移约束与待验收

以下是 Whale Deck 的实现要求，不代表上游已具备这些验证：

- 先实现 `ST-PER-01..08` 的实际 Persona 数据及选择规则，再由 Vue 原生快捷入口复用 C# 服务。保持 Authentik Subject、登录和授权事实不变；切换 Persona 不修改人类账户。
- 服务端按当前 Subject 核验列表、头像和选择，接口继续 BFF/CSRF/Origin 与酒馆权限。旧扩展的头像字符串只作导入来源标识，不拼成宿主路径或绕过资源授权。
- 原生快捷入口使用已有组件体系，验证当前/默认标识、名称/标题、鼠标与键盘、焦点返回、窄屏、暗色和减少动画。停用仅清理快捷入口及其请求，不删除核心 Persona 或聊天。
- 对退出、撤权、换号、单角色/群聊切换、延迟响应、快速开关和重启分别留证；过期响应不得重新显示其他身份的列表。图片损坏或不可达仍应允许可用的文字选择。
- 记录准确提交、实际依赖、保存后的选择、默认/聊天/角色锁关系和历史消息行为。源码审计、静态检查或界面夹具均不代替真实 Authentik 安装态。

Persona 核心规则另以[官方文档](https://docs.sillytavern.app/usage/core-concepts/personas/)及目标账本为准：锁定与临时选择分开，历史身份默认保留，重新归属是显式操作；配置备份不包含头像字节及聊天绑定。对应功能仍待实现。本扩展继续保持未签收，完整 66 扩展与 P0–P5 范围不变。
