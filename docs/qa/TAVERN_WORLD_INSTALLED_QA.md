# 激活配置与来源策略的共享安装态验收

本批只补独立QA与证据，不把JavaScript搬入C#业务路径。产品冻结为`efa6a655df22e0743068df198c4751669b8f4981`；本批helper来自另一个明确QA提交。它们既在生产构建浏览器夹具中执行，也将以同一源码及摘要放进独立无桌面KVM驱动，不复用实时工作树里的可变helper。

## 激活配置共享操作

`installed_tavern_world_activation_settings.mjs`通过产品界面修改递归、最大步数、最少激活及深度、百分比/cap、组评分和溢出提示偏好。先验证互斥规则确实阻止保存，再保存12.5%等值、重载读回、关闭保留47草稿、重读恢复31，最后恢复原配置。读回只使用同源GET，保存由真实按钮触发，校验200及no-store；没有绕开BFF、防伪、Origin或直接修改前端状态。

兼容夹具覆盖旧响应缺新字段和已有非默认规则，分别在1440及390宽度执行。同一helper四个专项首次均在关闭弹窗竞态处超时：isVisible把正在退出动画中的弹窗当作仍打开，下一次重开被跳过，稍后按钮消失。补关闭后明确toBeHidden等待，不修改产品、超时或业务断言；独立重跑4/4通过40.5秒。原失败截图和日志保留在私有world-installed-settings-browser-first前缀。

helper返回配置保存/恢复、草稿及分数预算的证据，同时明确runtimeActivationVerified=false、finalModelPromptVerified=false、completePermissionsVerified=false。完整模型请求、激活/时效/权限整轮须由各自真实证据证明，不能由这些字段改名或目录存在替代。

## 三种来源策略共享操作

`installed_tavern_world_source_order.mjs`创建5本临时书、每本2条常驻条目，Order依次900/700/1/500/0，显示顺序刻意改成UID1、0。通过页面把新书连接到全局、角色主/附加、聊天及Persona，另让同一书同时出现在全局与角色，检查去重归属。三种设置均通过同一配置保存helper修改，而后用已保存聊天的真实检查按钮读取结果。

| 策略 | 预期书索引次序，每书UID均为0、1 |
| --- | --- |
| character-first | 2、4、1、0、3 |
| global-first | 2、4、0、3、1 |
| evenly | 2、4、0、1、3 |

校验10条、书/配置版本、UI条目顺序、重复书归属global、Persona来源、没有泄露正文、相同snapshot的3+7分页，以及设置变更后旧snapshot精确409。最后恢复四种原绑定及原策略和激活设置，通过页面删除5本临时书并逐个GET404。保留原来非空的四范围书、主书及其他设置，不把清空测试数据当作恢复成功。桌面和390宽度都有截图。

完整helper首轮在Persona入口失败：浏览器HTTP夹具遗漏真实的Persona enter协议，错误返回通用items对象，导致页面异常及缺少按钮。按现有客户端/C#契约补settings/conversation/selectedId/choices，并增加零pageerror检查，不改产品或查询选择器以掩盖问题。第二轮同一完整helper1/1通过2.0分钟。该多资源流程预先使用180秒用例预算，并非失败后放宽；首次失败和trace保留在world-source-order-shared-browser-first前缀。

浏览器夹具的三个排序响应是此前真实原生测试的明确案例，用于验证UI操作链，不是另一套生产扫描器。480固定源排序黄金及真实PostgreSQL/HTTP证据保持原归属；真正KVM运行完成前不签收来源策略实装。

## 完整关联回归

相关生产构建完整浏览器42/42通过4.2分钟，覆盖既有聊天/世界书整轮、四个配置共享操作和完整来源共享操作；类型检查、lint及指定文件Prettier通过，两个安装helper另有Node语法校验。截图已核对390尺寸来源显示和顺序。API响应在浏览器场景中是明确夹具，不据此宣称BFF或真正安装态通过。产品的真实PostgreSQL/Kestrel/BFF235项保持原提交归属，本批未改产品源码、依赖、数据库或实际master。

## 准确产品CI与发布包

`efa6a655`的[准确CI 48421613851](https://github.com/leng125172-code/whale-deck/actions/runs/48421613851)全13项成功。六份独立下载并校验SHA的原始浏览器作业通过数为157、166、140、151、152、139，共905，保存在私有efa6a655-ci-前缀；本批新增5个QA用例不回填为该产品CI。

同一提交完整包构建驱动退出0，732文件独立安装器校验通过，708个宿主文件另行sha256sum逐份检查通过。Agent/MaintenanceHost自包含.NET及Pkcs均为10.0.13，数据库平台固定`5b7ffaf3e9216e47ccab956dadef12f900891e07`。完整release.tar SHA-256为`75ac6313b5acbec394cd6dda693ad13fde2b098f0bce7249d7b07ad5a977eb10`，同批生成独立whaledeck-install.sh及校验文件。私有发布目录为`/data/GitRepos/.whaledeck-vm-qa/install.OICvIppH/release-world-activation-settings.owd57rms/`。只在冻结发布副本里建立候选master引用用于bundle，实际仓库master未提升。

后续独立来宾采用新底盘子盘、合成身份和SSH钥匙，所有酒馆helper从固定QA提交提取、逐份摘要验证并与产品提交分别记录。属于已验证底盘的离线升级，不冒充干净在线/无网卡离线首装、完整生成/时效或物理工作站。原通过及失败来宾磁盘继续保留。

## 独立QA准确CI和新来宾启动

独立QA为`4214e574dbc0fe84495363d2778b584ed0f3f1ce`，其[准确CI 48426949938](https://github.com/leng125172-code/whale-deck/actions/runs/48426949938)全13项成功。六份独立取得的原始浏览器日志通过数为157、166、145、151、152、139，共910，各文件SHA记录在私有4214e574-ci-browser-counts.json；首轮两个下载遇到EOF/TLS超时，保留已成功文件后重新取得缺失文件，未将日志获取失败算作CI失败或通过依据。新增五个QA场景与产品efa6a655的905分开记录。

独立来宾于2026-12-10 07:05启动，产品固定efa6a655，19份helper从4214e574冻结、摘要核对并预先逐份导入。虚拟机使用QEMU/KVM直接后台启动，16核、32GiB，`-display none -vga none`，因此没有桌面窗口，也不登记到virt-manager。私有实验目录`tavern-activation-settings-installed.wblos4ch`中的VIEWING.md提供系统串口日志和真实浏览器业务日志的查看方法。运行期间以实际PID/启动时刻、launch-observed.json和不断写入的分项回执核实，不以预先生成的plan当作已运行。准确全局设置及来源策略helper和多账号整轮终态仍需各自回执，启动本身不算验收通过。

2026-12-10 07:38，该同一来宾已经完成激活设置共享helper，私有world-activation-settings-receipt.json SHA-256为`5cf88e8d43fadb6dfc77978b645d86bb62223d3d4f71ffbd353c0cf9222c2f18`，QA helper摘要为`82fca2854d764c4b473f829b5e4d5da8a5369c22d1923a8f45a34cbf16f04828`。实际配置版本3→4→5，持久化、互斥阻止写入、小数预算、刷新读回、关闭保留草稿、重新读取放弃草稿和恢复原配置均通过。该分项明确保留runtimeActivationVerified=false、finalModelPromptVerified=false、completePermissionsVerified=false；来源三策略与后续多账号整轮仍在运行，不能提前签收整轮。

随后同一来宾的来源三策略共享helper实际通过，world-source-order-receipt.json SHA-256为`744823a1d6f277e7e97b7f54256f45fbb1ed713a135d24a96e442929d660e56f`，helper摘要为`4cb7d2c366e2a46777a4d79570a053a4dde53852a2cf5d2c83e6bee355b10bd5`。三策略配置版本6、7、8，各10条，稳定UID、重复书去重、同快照分页及过期拒绝均通过；四范围原绑定和原设置恢复，5本临时书逐个删除。activationEvaluated及finalModelPromptVerified仍为false；角色主书三格式、基础宏亦已经取得后续分项回执，过滤及多账号整轮终态继续。

## efa6a655 产品与 4214e574 QA 的实际整轮通过

该同一来宾于2026-12-10 07:53:37结束，驱动实际退出0，从启动计2884.321353秒。串口记录systemd-poweroff及2872.450318秒Power down，原QEMU PID已不存在，正常关闭后磁盘和截图保留，没有为取得通过而重启或替换来宾。state.json、完整回执、19份冻结helper及来源摘要重新逐一核对，结果存于私有terminal-verified.json。

除新增全局激活设置和来源三策略外，既有聊天、9MiB以上600消息JSONL、提示词、角色覆盖、Persona及其图片/绑定/备份/转换、四范围世界书、初始关键词、角色主书三格式、基础宏、过滤六场景及五种外来JSON均通过。真实Authentik owner/peer/denied三账号完成自己的操作、跨账号拒绝及无酒馆权限拒绝；撤销owner组权限后，原会话被立即拒绝，角色和世界书的可见私有数据清除。私有引用带CSRF读取200、缺CSRF精确400沿用既有独立helper契约；不放宽为泛化状态断言。

| 私有证据 | SHA-256 |
| --- | --- |
| installed-receipt.json | c94b8d5263ba95ce0013d0a8796d37a0dced726318e02ff10c5c2905a5918642 |
| world-filters-receipt.json | 2212f07be7dde07884b617ceed364c814a8b5b87f8c370952d444acddf2f3d99 |
| browser-proof.log | 4fa74af694267d051595d1a96afd199f4d12f6255376d7d5f2e74f8c29578005 |
| qa-provenance.json | 846cb683d94536cd02ace01a24f022e41fde4e4873f4729734859fc391c16337 |

本轮仅证明固定efa6a655产品与4214e574独立QA的离线升级及上述安装态操作。freshInstallation=false、fullActivationPromptVerified=false保持，不回填干净在线/无网卡离线首装、完整时效/生成、物理工作站，亦不回填后续86add92d条目配置组件实装。原所有失败来宾继续保留，实际master未提升。

全部59主任务、272ST、6PET及16供应商/Live2D门槛、采购单托管、同版本在线/无网卡离线首装、真实工作站和最终可部署master范围保持。
