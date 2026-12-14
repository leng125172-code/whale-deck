# HTTPS 发布计划中的固定证书引用

草稿中的证书编号、版本、公开摘要和 TLS 监听已进入五分钟签名计划。计划可以准备和重放，[加密包已随计划保存](WEBSITE_TLS_PLAN_DELIVERY.md)；[加密传递及 Agent 缓存](WEBSITE_CERTIFICATE_DELIVERY.md)已有组件实现，[证书传递 RPC](WEBSITE_CERTIFICATE_STAGE_RPC.md)已实现，[HTTPS 运行检查](WEBSITE_TLS_RUNTIME_CHECKS.md)已有组件，[已确认计划的后台 TLS 执行](WEBSITE_TLS_WORKER.md)已接通，[API 和页面](WEBSITE_TLS_API_UI.md)已另行通过受控接口及浏览器测试，新版完整包尚未验收。旧的直接入队接口继续返回 `WEBSITE_HTTPS_PUBLICATION_UNAVAILABLE`。

## 计划与配置

[计划记录](../../src/WhaleDeck.Application/Sites/WebsitePublicationPlanning.cs)明确保存所选证书引用，并绑定草稿修订、运行实例、端口分配、前后配置摘要及用户登录。HTTP 计划省略新的可空字段，沿用原 JSON 格式和摘要。重放不延长原到期时间，也不改用当前证书。

[公开引用配置](../../src/WhaleDeck.Application/Sites/SiteTlsReferenceBinding.cs)只使用编号、版本、摘要和路由生成配置，不含 PEM 或私钥。其输出和配置摘要与证书材料校验版逐字节一致；共享监听不能混用 HTTP 与 TLS，同一证书修订不能对应两个材料摘要。已经带有 TLS 引用的运行计划不能再次作为材料配置的底层计划，避免重复叠加产生不一致结果。

[准备事务](../../src/WhaleDeck.Infrastructure/Persistence/WebsitePublicationRepository.Planning.cs)按目录锁、证书用户锁的顺序执行。新计划检查当前归属、固定版本、材料摘要、名称、时间及密钥可读取状态，提交前再次检查授权和证书。旧计划在证书变化后仍可按原请求读取，确认时会重新检查并拒绝过时引用。

准备不创建任务、outbox 或持久发布锁。执行路径另行检查当前证书、原期限和 Agent 能力；支持 TLS 的 Agent 才能执行已确认计划，旧的直接入队接口仍拒绝 TLS。

## 初次测试（165bcfda）

七条新增单测覆盖公开引用与材料版输出一致、证书变化影响摘要、集合冻结、共享端口冲突、修订冲突，以及 TLS 和旧 HTTP 签名计划的序列化。连同原配置、草稿与发布用例，首次专项为 51 条通过。最终完整单测 6,675 条通过、零跳过；完整集成 1,312 条通过、65 条依赖专项跳过。原生数据库用例在下述独立整轮中实际执行，不把完整集成中的跳过计为通过。

最终 PostgreSQL 整轮 `website-certificates-native.zirk6we5` 为 41 条通过、零跳过。新用例在专用非超级用户数据库中实际准备和签名 TLS 计划，核对引用、原请求重放和原期限；证书替换后，旧计划保持但确认被拒绝。提交前过期或撤权会回滚新计划；确认及直接入队被拒绝后，任务、outbox 和持久发布锁均为空。

引用生成器已放入实际 Nginx 测试：`site-tls-native.f5pdzh5x` 的十次 HTTPS 请求、六次拒绝、换证书和同容器进程重启通过。生成器先比较材料版与引用版的完整字节及摘要，再使用引用版配置启动 Nginx。`static-sites-native.htih3m2l` 的 18 个 HTTP 回归请求也通过。三组测试进程均退出 0，三个自有容器及四份合成私钥已删除。

首轮构建因取消令牌参数顺序不符而失败，调整参数位置后专项通过。第一组原生数据库和 Nginx 也分别通过，记录 `_p59vsqr`、`tqmvzioa` 保留；随后补充重复 TLS 叠加的拒绝检查，再对最终源码执行上述整轮。原结果未改写，没有通过增加超时或重试取得结果。

这些是服务、存储和配置组件测试，身份回调和时间边界按用例明确控制。没有部署新版完整包，也没有验证真实 Authentik 下的 TLS 页面发布。

## 下一步

加密包已与计划一起保存，确认前会复核。[证书传递](WEBSITE_CERTIFICATE_STAGE_RPC.md)和[HTTPS 运行检查](WEBSITE_TLS_RUNTIME_CHECKS.md)已接入[后台发布任务](WEBSITE_TLS_WORKER.md)，[过期包回收](WEBSITE_CERTIFICATE_DELIVERY_RETENTION.md)也已实现。API 的 Data Protection 密钥库继续留在 API 服务中。

[API 和页面](WEBSITE_TLS_API_UI.md)已另行测试；接下来完成真实登录业务和新版整包安装。证书信任、吊销、ACME、续期和到期告警仍待开发。
