# 加密证书包的私有传递

Worker 现在可以读取已确认发布计划中的加密证书包，通过本机 Unix Socket 交给 Agent，保存到对应的私有证书目录。这个操作只保存证书，不切换 Nginx 配置。[后台 TLS 发布](WEBSITE_TLS_WORKER.md)已接入这项传递服务，[API 和页面](WEBSITE_TLS_API_UI.md)已另行测试，新版完整包尚未验收。

## 传递时检查什么

Worker 从数据库读取原计划和原加密包，核对任务仍在执行、发布锁属于该任务、租约未过期、当前用户仍是管理员且登录会话有效。证书必须仍处于活动状态，版本和公开摘要必须与计划一致。读取结束前和传递返回后都会再检查。Worker 不需要 API 的 Data Protection 密钥库。

Agent 使用独立的 `StageCertificate` RPC。能力令牌绑定整个请求，包含公开计划、运行实例、租约和加密包；旧的仅方法令牌、不同方法、修改请求及重复令牌都会被拒绝。预期证书信息来自计划和本机登记，不从包自身取值作为核对依据。

保存前，Agent 会复查运行实例、本机登记、当前发布版本、证书域名与有效期、包和租约的期限。目录权限为 0700，证书与私钥文件为 0600。相同内容重试返回 `Present`，不会覆盖已有修订。

接口要求协议次版本至少 103，同时声明 `websites.confirmed-publication` 和 `websites.certificate-stage`。旧发布和查询 RPC 的请求格式没有增加证书字段；每个方法仍分别检查请求大小。私钥明文不经过 RPC，也不出现在返回值中。

实现位置：[Worker 服务](../../src/WhaleDeck.Application/Sites/WebsitePublicationCertificateStaging.cs)、[数据库读取](../../src/WhaleDeck.Infrastructure/Persistence/WebsitePublicationRepository.CertificateStage.cs)、[客户端](../../src/WhaleDeck.Infrastructure/Agent/AgentGateway.WebsiteCertificateStage.cs)、[Agent](../../src/WhaleDeck.Agent/Services/WebsitePublicationGrpcService.CertificateStage.cs)。

## 测试范围

测试使用独占 PostgreSQL、当前 BFF 会话存储、受控身份目录、真实 HTTP/2 Unix Socket 和隔离 Nginx 容器。TLS 的确认与执行状态由合法数据库夹具构造，因为公开 TLS 队列仍关闭。测试直接调用生产 Worker 传递服务，不代表后台发布任务已自动传递 TLS 证书，也不代表 Authentik 登录或整包安装通过。

实际测试 `website-worker-native.8eb88vvg` 已通过。数据库原包经传递服务和 RPC 保存到 Agent，相同内容重试返回 `Present`，目录及文件权限正确，Nginx 使用这些私钥文件通过语法检查。8 项传输拒绝检查，以及管理员撤销、会话失效、错误租约、运行实例改变、租约到期和证书替换后的拒绝均通过。

原 HTTP Worker 的两次实际发布、三次 HTTP 检查，以及丢失回复后的只读查询也通过。完整后端单测为 6,707 条通过、零跳过；集成为 1,314 条通过、66 条专用依赖跳过。专用 PostgreSQL 整轮 `website-certificates-native.m5f517mt` 的 44 条全部通过，包含实际 4,096 份容量、拒绝与回收恢复测试。

生产 Agent 启动测试 `website-agent-startup.01lnhf6o` 通过，包含四个实际 Agent 进程、强制终止后的重新启动、登记变化与错误镜像拒绝。发布组件 `site-publication-native.e4wlihpy` 的真实中断恢复、只读重放和 Nginx 进程重启也通过。这些仍是隔离组件测试，没有实装新版完整包。

首轮编译发现新代码对只读字段赋值，修正后专项测试通过。实际测试先后发现夹具的变量重名、未使用 EF 重试策略，以及误走原 TLS 启动检查；修正夹具并保留原发布拒绝后通过。各轮原始日志保留。

## 后续工作

证书传递和[实际 HTTPS 检查](WEBSITE_TLS_RUNTIME_CHECKS.md)已接入[后台发布任务](WEBSITE_TLS_WORKER.md)，完成首次发布、换证书、回复丢失恢复和停用的实际测试。[API 和页面](WEBSITE_TLS_API_UI.md)已通过受控接口及浏览器测试，新包实装、真实登录业务和实体工作站仍待完成。证书信任、吊销、ACME 和续期继续开发。
