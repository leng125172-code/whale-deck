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

继续将此修复的准确提交打包，在独立来宾升级后重新执行真实 Authentik、角色库、备份恢复、聊天和撤权流程。来宾使用受限网络及指定社区资源中继，此流程不算无网卡首次离线安装验收。
