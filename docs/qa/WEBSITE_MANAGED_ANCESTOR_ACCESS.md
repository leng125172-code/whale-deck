# 网站安装失败：Agent 无法穿过托管父目录

在线和无网卡离线首次安装都未通过网站检查。原因是 Agent 打开目录时要求了不需要的读取权限。修复已提交，单元测试通过，完整安装仍需重测。

## 原因与修改

安装器将 `/var/lib/whaledeck-data` 设为 `root:982 / 0710`。Agent 的实际身份为 `999:982`，可以穿过这个父目录，但不能列出其内容。网站目录本身是 `root:root / 0755`，可正常读取。

`RegisteredSiteContent` 原来用 `O_RDONLY` 逐级打开目录，因此在父目录处失败。只读检查失败盘时，网站登记和资源配置均有效，私有运行目录仍为空，日志记录 `WEBSITE_RUNTIME_REGISTRATION_INVALID`。此前的组件测试使用可读的父目录，漏掉了这种安装布局。

修复为目录句柄添加 `O_PATH`，不再要求列出祖先目录。原有的目录类型、所有者、权限、禁止符号链接和身份重查仍然保留；实际内容目录仍须通过 `RequireReadable` 检查。安装器的 `0710` 权限无需放宽。

## 测试结果

- 新增两条非 Root 权限测试：允许穿过仅有搜索权限的父目录；拒绝读取没有读权限的内容目录。修复前两条都失败，修复后专项 14 条全部通过。
- 完整单元测试 6,624 条通过，零失败、零跳过，进程退出 0。
- 原失败盘的独立副本只更换了新 Agent。网站容器、网络、镜像、配额、目录挂载和 Nginx 配置检查通过，后续“运行中维护命令不产生修改”检查失败。该轮来宾检查退出 1，未进入重启验证，不能记为安装通过。
- 另一个独立副本只读调用维护命令，得到预期的 `SITE_RUNTIME_IDENTITY_UNSAFE`，退出 1，私有文件保持不变。诊断脚本和虚拟机退出 0。这只确认该次命令的行为，尚未解释上一轮检查失败的具体断言。

随后拆分了脚本中的检查步骤，分别报告维护命令返回值、套接字和私有文件变化。新的独立副本首次运行通过，重启时复现两种启动时序：套接字尚未监听，以及 Agent 启动校验持有发布锁、命令返回 `SITE_PUBLICATION_BUSY`。原来合并在一处的错误提示无法区分这些情况。

脚本现在先在 60 秒内等待实际 Unix Socket 连接成功和发布绑定文件存在。遇到发布锁忙时，每次都核对套接字和私有文件没有变化，再在 60 秒预算内查询；最终必须得到 `SITE_RUNTIME_IDENTITY_UNSAFE` 才能通过，其他错误或超时仍失败。

采用该脚本的新独立副本已完成首次运行和独立重启，来宾脚本及两次控制器均退出 0。重启中实际出现一次锁忙，之后按预期拒绝。两次 boot ID 不同，容器、网络、镜像、登记文件和私有文件保持一致，原失败父盘及冻结输入未变。父目录仍为 `0710`，没有扩大权限。旧失败日志保留；最早一轮没有记录具体断言，不能据后续复现补写其原因。

`deploy/validation/installed_website_runtime.py` 检查实际运行环境，只写自己的私有基线与回执。它不验证登录、页面操作或发布网站，结果中明确保留 `wholeWebsiteBusinessAccepted:false`。

上述副本只更换 Agent，API 和 Worker 仍属原发布，不能算同版本完整安装通过。下一步构建修复后的完整发布，在线和无网卡离线各完成首次安装、重复执行和重启；之后继续真实网站、采购业务和实体机测试。完整需求见 [P0–P5 目标](../GOAL_P0_P5.md)。

## 版本与原始记录

原失败发布的主 CI 13/13 作业和七个专用工作流全部成功。在线、离线首次安装均在核心服务、11 个容器配额和五缓存检查通过后失败；控制器及 runner 退出 1，没有执行重复安装和重启。失败盘、33 份控制输入和基础镜像均保留。

| 项目 | 值 |
| --- | --- |
| 原发布 | `386be5319a6cf76f29057719916fda7b93c7cff1` |
| 数据库平台 | `06041db08566bc4901fbeccfe314f0f8ed88f243` |
| 修复 | `d37b5b92e94731e448372dd2ae32bf972d69cdca` |
| 发布包字节数 | 2542110720 |
| 发布包 SHA256 | `346ff6e95d6f1d7861fd87de0e9a61cf84d7e92ceae30b7a63bfcf055e8ddb29` |
| 测试主机 | Ubuntu 26.04 amd64，8 vCPU、16 GiB 内存、普通 160 GiB 系统盘 |

本地私有 QA 目录保留：`full-site-maintenance-8x16.wwqrsx7o`、`site-full-readonly-diagnostic.spjmx3i5`、`site-managed-ancestor-repair.i51d5ol6`、`site-ancestor-cli-readonly.kha3itj5`，以及 `site-content-ancestor-{before-fix,after-fix,full-unit}.log`。

后续失败记录在 `site-ancestor-assertion.1ek30pdv` 和 `site-ancestor-listener-ready.cuxaqoi3`；最终通过记录在 `site-ancestor-listener-ready.6h2bs3_h`，独立复核结果为 `site-ancestor-repair-first-reboot-independent.json`。

最初的双系统盘只读诊断受重复文件系统标识影响，没有运行预期脚本。该日志也保留；后续通过用户态读取镜像分区和 journal 完成取证，未修改原失败盘。
