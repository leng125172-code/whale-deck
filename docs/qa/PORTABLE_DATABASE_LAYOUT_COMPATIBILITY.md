# 数据库存储布局的不可变版本预检

2026-12-12。在数据库隔离分支 `94ca53e` 完成两种布局原生验收、`41b9c0e` 后续改用同摘要官方镜像默认值的基础上，WhaleDeck 接入数据库目标版本声明。此批是安装/发布的兼容预检组件，完整运行、文件/应用历史、开发空间和整包安装仍待统一。

## 行为

`whaledeck-layout-compatibility.py` 继续使用固定 Git、禁用 hooks/fsmonitor/replace/global config，并设置 `GIT_OPTIONAL_LOCKS=0`。新增 `database-source` / `database-release` / `emit-database-release`，沿用现有控制器文件，不扩大维护控制器快照集合。

源码目标只读取准确提交的 `bootstrap/storage-layout-support.json` 普通 blob；声明中的 schema 和版本数组严格有界，不接受重复、布尔值、未知字段或链接。工作树同名文件不能改变提交的能力。数据库与 WhaleDeck 管理根使用不同声明键，不能互相冒充支持。

发布构建传入 `--database-repository` 和同一准确 `--database`；生成 `capabilities/database-storage-layout.json`，其中 `databaseRevision` 必须等于发布 manifest 的数据库提交。归档、清单和成员摘要验证覆盖这份文件。可以提供已准备的同版声明，不能同时混入另一份生成来源；旧包没有这一成员时继续解析，但是否允许安装由实例的登记状态决定。

预检只读取固定 `/etc/database-platform/storage-layout.json` 的兼容版本需求，不执行目标源码或读取私有环境。配置必须是 Root 所有、不可写给其他用户的规范普通文件，限制大小、链接数、模式、重复字段、版本类型，读取期间元数据保持。它不代替数据库自身对完整 schema、UUID、持久挂载、31 目录、凭据及 FD 的实际检查。

已有登记即要求目标明确支持，旧默认路径也一样。这样旧目标不能忽略新登记的挂载丢失及空目录保护。已安装固定存储 boot helper 却丢失登记时拒绝，不能回退历史无登记模式。内部预检的 `--require-database-layout` 可用于尚无登记的新布局要求；本批没有向总安装器开放运行/备份路径参数，也没有移走原数据。

源码安装在 fetch 后、checkout/merge 前检查数据库提交；首次 clone 或远端不可用沿用当前干净分支后，也在依赖部署前检查实际 HEAD。预构建包在升级账本、包安装和服务修改前检查；升级在导入历史后再核对实际数据库目标。手动恢复仍沿用既有状态与镜像门禁，并经过包布局预检。

## 实际验证

本机完整 177 项平台测试零跳过通过，38 项发布测试和空 PATH 安装入口检查通过。新增真实 Git/归档子场景包括：脏工作树不能改声明；旧/错误版本在移动 HEAD、索引或私有配置前拒绝；准确目标可正常快进；包声明缺失、版本不支持、数据库 SHA 不同均在账本和包/服务边界前拒绝；正确包可越过这些边界。没有用纯文本源码断言替代实际 CLI。

随后新建 Ubuntu Server 26.04 amd64、2 CPU / 4 GiB、无桌面、实际 `-net none` 的干净 KVM 来宾 `whale-db-layout-native.7urls5xu`。实际 PID、工作目录、硬件和 QMP running 独立核对；最终进程结束并正常关机：

| 执行身份与范围 | 实际结果 |
| --- | --- |
| Root 兼容性 | 15 通过、零跳过 |
| Root 发布与 CLI | 38 通过、零跳过，含真实 Git bundle、归档与独立安装器 |
| UID 12345 平台回归 | 177 发现，174 通过、3 个既有 ACL 检查因没有 POSIX ACL 工具跳过；跳过不计通过 |
| UID 12345 追加拒绝检查 | 2 次实际通过，属于上述套件的重复边界复核 |
| Root 读其他 UID 的真实仓库 | 管理根和数据库两个准确提交读取成功，索引内容、所有者、inode 和时间保持，无 index.lock |
| 冻结来源 | 4409 介质文件及 4393 源码载荷保持，并在文档更新前逐份与当前工作区匹配；14 份原有无关改动摘要保持 |

原始日志 SHA256 `44e862f236bbc37ded5f08a13c973bb70310512107f9856a602ca5636ae6daa5`；ISO SHA256 `5e7f2e00ad51e6596e6bbea7fae991ea3f79fae2438982a379b7fa560e263d75`。原基础镜像 SHA256 `28e6cfe70a195c262710462f8047639f7948b48adcb4a3f1417fe1a53850ab6d` 保持。[机器可读证据](portable-database-layout-compatibility-20261212.json)含六个实际改动源文件摘要。私有原件保存在 `/data/GitRepos/.whaledeck-vm-qa/install.OICvIppH/` 对应目录，不上传私有凭据或现场配置。

首轮 `whale-db-layout-native.rgokhxk6` 实际失败：QA 介质漏了被扩大套件所需的源码夹具，还用 Root 执行了按普通用户所有者假设设计的现有测试；150 发现项，7 failures / 56 errors / 6 skipped。原日志、盘、介质及独立失败记录保留；修正仅发生在新 QA 介质及调用身份，产品检查没有放宽。新轮仍明确保留 3 项 ACL 环境跳过，不宣称本轮完成 ACL 原生验收。

## 下一步

固定数据库提交和声明只是完整集成的一部分。总安装器仍有旧存储路径前置，文件/应用备份和开发空间仍需贯通；加固服务私有挂载须验证实际 bind 来源，保护能力须按应用实际数据源及目标物理拓扑判定。后续完整发布还要处理既有镜像站配置与官方同摘要默认值之间的兼容预检，不能擅自覆盖私有镜像配置。

继续完整支持/资源/CPU 矩阵、同版在线与实际无 VNIC 离线首装/重放/重启、采购真实业务/持久化恢复、原实体工作站及全部 59/272ST/6PET/16 门槛。master 未因此提升，准确提交的 CI 与完整包也须分别核对。

## f9c58f0b 准确首次 CI 闭环

2026-12-12，准确提交 `f9c58f0b08294f0bae2800982b2fa5aa3b1c34f3` 的 [CI 48854252598](https://github.com/leng125172-code/whale-deck/actions/runs/48854252598) 已独立确认 attempt 1、13/13 作业成功。全部 13 份原始日志已保存并计算 SHA256；未以旧 f4a6388f 的成功替代本批。

- 六份原始浏览器日志分别 212、203、205、232、197、186，通过合计 1235，每份均核对终态与摘要。
- installer 原始 177 平台、38 发布、585 容器文件、870 回收检查通过，日志 SHA256 `49c5c43cf227363ea073baa9b759b4cec029bc02b6c54ebc42943bf6c42c4323`。
- backend 原始 6340 单元零跳过、1266 集成通过加 58 个专用环境跳过；日志 SHA256 `610e69f5d1c93520f54e70a60e316d1f8fdb57e1dbf9c50647539df28817c1f5`。
- PostgreSQL、Valkey 原生门禁、维护 socket 和前端聚合等其余作业均成功，完整源 SHA、首次尝试与 13 作业集合独立核对。

原件与独立结果在私有 QA 根的 `database-layout-guard-job-*.log`、`database-layout-guard-ci-state.json`、`database-layout-guard-ci-jobs.json` 和 `database-layout-guard-ci-independent-verification.json`。这闭合上述版本兼容组件的准确 CI，不涵盖之后工作区中新增的存储适配、文件备份格式 2 或动态服务权限，也不签完整通用安装与最终 master。
