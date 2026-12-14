# 网站内容登记与仅穿越权限的托管父目录

## 完整发布首次安装失败

`386be5319a6cf76f29057719916fda7b93c7cff1` / 数据库平台
`06041db08566bc4901fbeccfe314f0f8ed88f243` 的准确完整包为
2542110720 字节，SHA256 为
`346ff6e95d6f1d7861fd87de0e9a61cf84d7e92ceae30b7a63bfcf055e8ddb29`。
746 份载荷、六组件、54 份许可、三能力声明、八个固定依赖及采购载荷已独立核验。
该提交的首次主 CI 13/13 作业及七个专用工作流全部成功；这不代表本次实装通过。

同一干净 Ubuntu 26.04 amd64 基础、8 vCPU / 16 GiB / 普通 160 GiB
系统盘的在线和实际无 VNIC 离线来宾，均在首次安装的核心服务、11 容器配额及
五缓存实际检查通过后，于新增的网站运行时回执检查失败。控制器真实 wait、runner
均退出 1，未达到同包重放和独立重启。两份失败盘、33 份冻结控制输入及基础镜像保留。

只读提取在线失败盘：Root 网站登记和资源登记有效，Agent 实际 NSS 身份
`999:982`，私有目录 `0700` 仍为空，日志记录
`WEBSITE_RUNTIME_REGISTRATION_INVALID`。托管父目录为 `root:982 / 0710`，
网站内容目录为 `root:root / 0755`。父目录只授予 Agent 穿越权限是预期安装行为。

`RegisteredSiteContent` 逐级打开目录时原用 `O_RDONLY`，额外要求列目录权限，
因此无法穿过合法的 `0710` 父目录。此前最小组件来宾的父目录可读，未覆盖此安装布局。
首次只读双系统盘诊断因重复文件系统标识没有运行预期脚本，其日志保留，不计验收；
随后通过用户态读取镜像分区和 journal 完成取证，原失败盘未修改。

## 修复与验收边界

目录句柄增加 `O_PATH`，继续保留 `O_DIRECTORY | O_NOFOLLOW | O_CLOEXEC`、
逐层所有者及权限校验、`statx` 身份绑定和重查。实际内容可读/可搜索仍由
`RequireReadable` 按有效身份检查；登记 JSON 仍用只读文件句柄读取。
不扩大托管目录权限，不修改安装器的 `0710`。

新增两条真实非 Root 文件权限回归：仅可穿越的祖先目录允许登记和重查；
实际内容目录不可读时必须返回 `SITE_CONTENT_RUNTIME_UNREADABLE`。
修复前两条均在登记打开处失败；修复后网站内容登记专项 14 条通过、零跳过。

新增 `deploy/validation/installed_website_runtime.py` 是自有无桌面 KVM 的只读运行时
检查，已用于发现上述真实首次安装失败。它核对实际 NSS、Root 登记、原生镜像与容器、
配额、隔离网络、只读绑定目录身份、Nginx 配置、自动重启标记、安装维护命令及跨阶段
持久化。探针只写自己的私有基线与回执，并显式返回 `wholeWebsiteBusinessAccepted:false`。
它不替代 Authentik/BFF/Vue/Worker 的完整网站业务验收。

修复候选完整单元测试 6624 条通过、零失败、零跳过，真实进程退出 0。
失败盘独立副本实测、新准确发布的在线/无 VNIC 六阶段、
真实网站及采购业务和原实体机仍须分别取得证据。59 主项、272 ST、6 PET、16 子门槛
及最终可部署 master 继续，不能因本项局部测试通过记整体完成。

本地原始证据位于私有 QA 根目录下的 `full-site-maintenance-8x16.wwqrsx7o`、
`site-full-readonly-diagnostic.spjmx3i5`、`site-content-ancestor-before-fix.log`、
`site-content-ancestor-after-fix.log` 和
`site-maintenance-matrix-first-failure-independent.json`。
