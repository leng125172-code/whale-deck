# 静态网站的 TLS 配置

HTTPS 配置组件已实现，真实 Nginx 握手、证书替换和进程重启测试通过。页面发布、证书私钥下发及安装包仍未接入这部分功能，当前用户入口继续按原 HTTP 流程工作。

## 配置检查

[StaticSiteTlsConfiguration](../../src/WhaleDeck.Application/Sites/StaticSiteTlsConfiguration.cs) 使用已分配端口的站点快照，明确选择哪些监听启用 TLS。所选证书必须覆盖站点的全部域名或 IP，且在有效期内。同一监听端口上的多个站点须使用相同协议；同一站点可在不同端口保留 HTTP 和 HTTPS。

配置固定证书编号、版本和公开材料摘要。更换证书会改变配置版本，不改变端口分配。证书与密钥的路径只由这些已校验字段生成，不接受输入路径、变量或 Nginx 指令。配置快照只保留公开证书，调用方释放私钥后仍可使用。

[Nginx 配置生成器](../../src/WhaleDeck.Application/Sites/StaticSiteNginxConfiguration.cs) 限定 TLS 1.2/1.3，关闭会话票据及缓存。域名站点没有显式默认站点时，未知或缺少 SNI 的握手被拒绝；IP 访问须使用明确配置的默认站点及匹配的 IP SAN。实现依据为 [Nginx SSL 配置说明](https://nginx.org/en/docs/http/ngx_http_ssl_module.html#ssl_reject_handshake)。不会自动开启 HTTP 跳转或 HSTS。

配置检查不建立证书信任，也不代替用户、会话和资源授权。证书的信任及吊销验证仍需另行实现。

## 实际测试

新增 11 条[单元测试](../../tests/WhaleDeck.UnitTests/Application/StaticSiteTlsConfigurationTests.cs)，连同原静态配置与端口分配共 60 条通过。完整后端单测为 6,664 条通过、零跳过；完整集成测试为 1,312 条通过、64 条专用依赖测试跳过。原 HTTP 配置的真实 IPv4/IPv6、域名、默认站点、隐藏文件及写入拒绝共 18 个请求也通过。

[原生测试脚本](../../deploy/validation/validate_site_tls_native.py) 使用项目固定摘要的 Nginx 镜像。容器没有网络、宿主端口或额外权限，根文件系统及绑定目录只读；通过容器内的回环连接执行实际握手，客户端仅在各自内存上下文中信任合成测试证书。

通过的十次 HTTPS 请求覆盖 RSA/ECDSA、TLS 1.2/1.3、同端口 SNI、别名、IPv4/IPv6 SAN、换证书及真正重启后的访问。IPv6 SAN 用例检查的是证书身份，连接仍走容器内 IPv4 回环；原 HTTP 回归另有实际 IPv6 连接。

六次拒绝分别为未知 SNI、域名端口缺少 SNI、不受信任的证书、错误 IP SAN、TLS 1.0 和 TLS 1.1。旧协议用例收到服务端协议版本拒绝。错配私钥的候选配置由真实 `nginx -t` 拒绝，原配置及证书保持可用。换证书后另一个站点保持，重启同一容器后仍返回新证书。

最终记录为 `site-tls-native.1osg6vnd`，构建、生成器和脚本均退出 0。源文件、实际容器检查、公开证书信息、请求摘要与日志已保存。11 条访问日志仅含站点、状态、字节和耗时；四份合成私钥创建时为当前用户所有、权限 0600，收尾均已删除，自有容器也已删除。首轮通过记录 `site-tls-native.gjtuv3ds` 保留；最终轮增加了原始容器记录、日志条数和密钥错配原因检查。

新增单测最初因 `params` 调用中的目标类型 `new()` 无法推断而编译失败，未执行测试。明确写出 `StaticSiteDefinition` 后，60 条专项及完整单测通过；未修改生产逻辑来绕过该错误。

集成结果的首次只读复核误以为 TRX 汇总的 `notExecuted` 会包含 xUnit 跳过数，该字段实际为零。改为逐条核对 1,312 个 `Passed` 和 64 个 `NotExecuted`，与原运行输出一致；原 TRX 未修改，也未重跑测试。

## 继续接入

固定证书修订已接入[草稿服务和数据库](WEBSITE_DRAFT_TLS.md)，并可准备[签名发布计划](WEBSITE_TLS_PUBLICATION_PLANS.md)，各部分测试单独记录。接下来完成受控私钥下发、Agent 私有文件保存及实际 HTTPS 探测，并补页面操作。须同时处理证书被替换或删除、权限撤销、响应丢失和进程中断；不能把 API 的 Data Protection 密钥库复制给 Worker。

当前测试由脚本布置合成密钥、切换候选配置，不是产品发布事务，也没有部署新版完整包。站点 HTTPS、ACME、续期和到期告警仍未完成，P3-03 保持“部分实现”。
