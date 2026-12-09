# 酒馆请求的代理时限

## 安装态故障与证据范围

2026-12-09，`36bbba39` 的独立无桌面 KVM 安装态复验，在真实 Authentik 登录后的角色库列表和重新打开角色时收到 503。受限诊断仅返回六个既定容器的健康、重启、OOM、内存上限及来源版本；当时 API、网关、Worker、Authentik server/worker 和 PostgreSQL 均健康，重启计数为零，OOM 为 false。随后角色库备份读取返回 200。记录保留在私有验收目录 `tavern-swipes-diagnose.bgmdm8x1` 的 `api-failures.json`、`runtime-diagnostic.json`、`backup-response-diagnostic.json` 和串口日志中。

该轮未通过完整角色库、聊天与撤权流程，不能记作成功。来宾执行清理后正常关机；QEMU 使用 `-display none -vga none`，未登记到 libvirt。其磁盘和日志保留，是否运行以实时进程为准。

源码检查发现 MaintenanceHost 通用代理仅有 5 秒活动时限，短于 API 的 Authentik 依赖时限。以下原生测试复现了这个边界；尚不能据此认定历史每次 503 的唯一来源，也不能以原生代理测试代替修复版本的安装态复验。

## 有界的专用路由

- `/api/v1/tavern/{**remainder}` 与 `/api/v1/ai/conversations/{**remainder}` 使用专用 35 秒活动时限，保留原始 Host。现有角色卡上传、CHARX 和社区导入专用路由优先级更高。
- 合法 UUID 聊天的 `archive.jsonl` GET/PUT 使用单独的 125 秒代理时限，维护入口和 Nginx 都保持 16 MiB 请求上限。客户端导入和导出为 120 秒；Nginx 客户端请求体闲置时限仍为 30 秒。
- 角色库及聊天客户端的普通请求为 30 秒，已有角色卡 45/55 秒覆盖值保留。其他业务的通用客户端和代理时限不变，健康检查仍使用 2 秒代理预算。
- 不自动重试任何写请求，不扩大 API 限流，不改变 BFF、CSRF、Origin 或资源授权。

## 本地验证

- 19 项维护代理相关原生测试通过。实际 loopback HTTP 上游在 6 秒后返回正文：旧 5 秒代理产生维护 HTML 503，专用 35 秒代理返回 200。复制 POST 只执行一次。实际发送 9 MiB 的 JSONL 请求体，返回准确字节数 9437184，写入一次；相邻无关路由返回 404。
- 使用真实 Nginx 镜像及当前配置进行隔离验证，语法通过，JSONL 路径的 9/16 MiB Content-Length 被接受，超过 16 MiB 返回 413，不支持的方法拒绝，相邻路径保留默认限制。这部分使用请求头探针，不作为实际大文件端到端上传的证据。
- 前端 lint、格式及生产构建通过。7 项生产构建 Chromium 聊天场景通过，使用接口夹具验证 UI，不替代实际 Authentik 和持久数据验收。

## 修复版本的安装态复验

`cfea1de7bf827d1c01aa29ade2727fdbb20db378` 的完整 CI 全部通过。准确提交的发布包独立校验 732 个文件；在新的 16 核、32 GiB、无桌面 KVM 来宾上，从原已验证基线执行产品离线升级。固定数据库平台版本 `5b7ffaf3e9216e47ccab956dadef12f900891e07` 保持，安装、迁移、11 个容器和宿主 Agent 就绪检查通过。

真实 Authentik 的 owner、peer 和 denied 三类临时账号，依次通过角色元数据保存/读回/复制/导出、收藏标签和组合筛选、批量分类、布局备份恢复、标签清理和导入预览、角色卡 token 排序、开场白和聊天编辑、分支/检查点、文本/JSONL 导出、超过 9 MiB 的 600 条消息档案、候选切换、五类外部聊天导入、基础上下文检查，以及账号隔离、卡片传输拒绝和即时撤权。脚本返回 PASS，驱动退出 0，串口记录 `reboot: Power down`，来宾正常关机。

私有现场为 `tavern-proxy-installed.fbd7nuoo`。423 个有界 API 响应样本中没有 5xx；其中包含预期的匿名、权限、归属及非法请求拒绝。计时包含浏览器验收脚本的请求节流，不能作为服务端处理时间。此轮未复发既有 503，不据单轮通过断言历史所有 503 的唯一来源。

主回执 `installed-receipt.json` 的 SHA-256 为 `b46a734eb1cb8c9a79d5fcfc8e5bffe21160770e435fef3922037b8ef9361323`。独立保留 `swipes-receipt.json`、`foreign-chat-receipt.json` 和 `context-receipt.json` 等 11 份业务回执、截图、串口及浏览器记录。此轮使用受限网络及指定社区资源中继，属于既有基线的离线升级验收，不算无网卡首次离线安装或整个 P4/P0–P5 完成。

后续 `e4f49f2e` 的准确提交 CI、独立包校验及新来宾离线升级通过，完成新增的私有提示词、角色覆盖和原三账号流程。493 个 API 响应样本无 5xx，驱动退出 0、正常关机；此前 `abdf9687` 的前端 HTTP UUID 失败保留并单独闭环，见[提示词实装记录](TAVERN_PROMPT_SETTINGS.md#http-修复版本的安装态通过)。两轮通过仍不能证明所有未来时限或上游故障已被消除。
