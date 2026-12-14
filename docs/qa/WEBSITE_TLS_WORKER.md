# 网站 TLS 后台发布

已确认的 TLS 计划现在可以由实际后台 Worker 执行。隔离环境测试完成了首次发布、换证书、Agent 回复丢失后的恢复和最后一个 TLS 站点的停用。[API 和页面](WEBSITE_TLS_API_UI.md)已另行通过公开 HTTP 实际发布及浏览器测试，新版完整包仍待验收。

## 执行条件

Agent 必须同时声明网站发布、证书传递和 TLS 发布能力，协议小版本至少为 104。只支持证书传递的旧 Agent 不会获得 TLS 发布资格。涉及原配置或新配置中的 TLS 站点时，都要求这项能力，包括停用最后一个 TLS 站点。

确认计划时重新检查证书归属、版本、内容、站点名称、有效期及原到期时间；事务提交前再检查一次。Worker 启动任务前检查原加密包的期限、证书公开材料及运行实例。检查失败不会取得执行租约或调用 Agent。直接入队的旧接口仍拒绝 TLS，只有已确认的计划可以执行。

首次发布和换证书先传递原加密包，再发布配置。Worker 没有 API 的私钥保护器或加密包生成器，只读取已保存的包。停用站点不需要重新传递私钥。

Agent 回复丢失后，新 Worker 查询原操作的持久回执。查询不包含短期加密包，也不重新发布；即使用户随后保存了另一份证书，原操作仍按确认时的修订结算。配置切换前后继续使用[HTTPS 运行检查](WEBSITE_TLS_RUNTIME_CHECKS.md)。

实现位置：[能力声明](../../src/WhaleDeck.Contracts/WebsiteTlsPublicationBinding.cs)、[确认事务](../../src/WhaleDeck.Infrastructure/Persistence/WebsitePublicationRepository.Planning.cs)、[启动检查](../../src/WhaleDeck.Infrastructure/Persistence/WebsitePublicationRepository.Tls.cs)、[执行服务](../../src/WhaleDeck.Application/Sites/WebsitePublicationExecution.cs)。

## 实际测试

`website-worker-native.drf6qimk` 整轮通过，控制进程与实际 Worker 均退出 0，测试期间源码保持不变。测试使用正式迁移、非超级用户 PostgreSQL、实际后台服务、私有 Unix Socket、Agent 发布组件和隔离 Nginx 容器。生命周期由产品服务创建，没有手工插入“执行中”记录。

| 操作 | 实际结果 |
| --- | --- |
| 首次 TLS 发布 | 传递证书并发布；TLS 1.2、1.3 均返回预期内容、证书和配置版本 |
| 重复确认 | 返回原结果；没有再次传递证书或发布 |
| 换证书后丢掉 Agent 回复 | Nginx 已提供新证书，数据库保留执行中状态和主机占用 |
| 新 Worker 恢复 | 只查询原回执并更新数据库；配置和缓存字节未变 |
| 恢复前再保存新证书 | 原操作仍按已发布修订完成，没有重新传私钥 |
| 停用最后一个 TLS 站点 | 数据库释放主机占用，新的 HTTPS 连接不再读取原站点；没有证书传递 |
| 确认前或启动前换证书 | 拒绝；没有 Agent 调用 |
| 确认提交期间或启动前到期 | 拒绝；没有任务或执行租约 |

上述操作共增加 3 次配置发布、2 次证书传递和 4 次外部 HTTPS 内容读取。原 HTTP 回归另外完成 2 次发布、3 次请求及回复丢失恢复。私有传递的受控生命周期夹具另外验证授权、会话、租约、运行实例、8 项传输拒绝、0700/0600 权限与 Nginx 语法；这组夹具不计入真实 TLS 发布次数。

完整单测 6,723 条通过、零跳过；完整集成 1,314 条通过、66 条专用依赖跳过。独立 PostgreSQL 测试 `website-certificates-native.zn6ea5io` 实际执行 44 条，全部通过，包含 4,096 份加密包容量及回收测试。单测、集成测试进程及 PostgreSQL 验证脚本均退出 0。

生产 Agent 启动回归 `website-agent-startup.5k1p11en` 完成四个实际进程、强制终止后重启、登记变化与错误镜像拒绝。发布组件 `site-publication-native.9fa45_ih` 的中断恢复及只读重放也通过。它们没有安装为宿主 systemd 服务。

首次构建因取消令牌参数顺序检查失败，修正后 46 项专项通过。第一次原生整轮 `website-worker-native.gh0obtga` 中真实 TLS 流程已经通过，随后旧传递夹具错误地要求证书缓存目录不存在，整轮失败。该检查现比较拒绝操作前后的全部文件；原失败日志保留，没有放宽执行条件、超时或重试次数。

## 尚未验证

本页后台测试的身份、管理员状态和时钟边界由夹具控制，没有经过真实 Authentik 登录或公开 HTTP 控制器；[后续接口和页面测试](WEBSITE_TLS_API_UI.md)另行记录。新版完整包、真实登录业务、在线及无网卡离线实装、实体工作站仍待验收。证书信任、吊销、ACME、续期和到期提醒尚未完成。
