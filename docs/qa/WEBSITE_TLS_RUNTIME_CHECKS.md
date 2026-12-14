# 网站 HTTPS 运行检查

Agent 现在能检查 Nginx 实际提供的证书和配置版本。发布组件已在隔离环境完成 HTTPS 发布、换证书和失败恢复；[后台 TLS 任务](WEBSITE_TLS_WORKER.md)也已通过实际发布测试，[API 和页面](WEBSITE_TLS_API_UI.md)已另行通过受控接口及浏览器测试，新包和真实登录业务待验收。

## 切换前后分别检查

切换前读取计划引用的私有缓存，核对证书与私钥是否匹配、公开修订摘要、站点名称和有效期。发布组件在生成候选配置前、最终切换前各检查一次。损坏、被替换或过期的缓存不会进入活动配置。

切换后，Agent 通过 TLS 1.2 或 1.3 连接 Nginx，检查远端证书与计划引用的叶证书一致，名称和有效期正确，再检查 HTTP 响应中的配置版本。缺少、重复或不匹配的版本响应头都会失败。响应头最多读取 16 KiB，底层 TLS 输入输出也有容量限制。

连接有两条实际路径：容器内部使用固定 `docker exec` 的 BusyBox `nc` 管道，由 .NET `SslStream` 完成握手；主机侧直接连接登记的本地 IPv4 或 IPv6 地址和端口。两条路径都核对证书和配置版本。主机侧不解析站点 DNS，也不使用代理；证书检查不下载缺失的签发者证书或吊销列表，不改动系统信任库。

这是对已配置证书的身份检查。已配置的自签名证书可以通过，不代表签发者受系统或浏览器信任，也不代替吊销验证。

## 持久化与恢复

发布清单现在为 TLS 检查保存证书编号、版本和公开摘要。HTTP 清单省略空的 TLS 字段，序列化格式与原来一致。恢复旧配置时，使用其原清单核验旧证书和配置版本；检查失败就保留未决状态。

实现位置：[发布组件](../../src/WhaleDeck.Agent/Sites/StaticSitePublication.cs)、[缓存读取](../../src/WhaleDeck.Agent/Sites/SitePublicationFiles.TlsRead.cs)、[TLS 检查](../../src/WhaleDeck.Agent/Sites/SiteTlsHealthProbe.cs)、[容器传输](../../src/WhaleDeck.Agent/Sites/SiteDockerTlsProbe.cs)和[主机连接](../../src/WhaleDeck.Agent/Sites/SiteHostHttpProbe.cs)。

## 实际测试

`site-tls-runtime-native.p28ich1h` 已通过。测试使用三个合成站点、私有证书缓存、实际 Nginx 容器及固定的本地 IPv4/IPv6 监听，检查了域名 SNI、别名、IPv4/IPv6 IP 证书和配置版本。五个 TLS 检查与一个 HTTP 检查写入实际清单，换证书后继续通过。

测试还故意提供错误的预期证书、配置版本及取消请求，并损坏独占夹具的私钥或替换为其他匹配材料。私钥不匹配、公开摘要不符和到期证书均在重载前被拒绝。新配置切换后的实际 TLS 身份检查失败时，发布组件恢复上一份 TLS 配置，重新核验成功；新组件实例可读取原恢复记录。三次实际 HTTP 内容读取未发生跳转。

25 条专项及原发布单测通过、零跳过。完整单测 6,718 条通过，完整集成 1,314 条通过、66 条专用依赖跳过。原 PostgreSQL 回归子进程的 44 条全部通过，实际 4,096 份容量及回收恢复通过。

完整回归的控制进程曾以 143 退出，原 PostgreSQL 子进程继续运行。没有重跑；后续捕获其退出状态 0，核对原 TRX、容量结果、输入与程序集，并清理原容器。控制进程的失败记录保留。

实际 Worker 与私有传递回归 `website-worker-native.c84ycdz9`、生产 Agent 启动与强制终止后重启 `website-agent-startup.t1x3bgeb`、HTTP 发布中断恢复 `site-publication-native.0axxo8d7` 均通过。

首轮构建因清理阶段的取消参数检查失败，修正后继续；一条缓存夹具放在 `/tmp`，被原目录权限检查拒绝，移到私有目录后通过。原生夹具首轮构建遇到数组格式检查，修正后实际测试通过。原日志保留。

## 后续工作

本页记录直接调用生产发布组件的测试，授权回调和证书由隔离夹具提供。随后[后台 TLS 发布](WEBSITE_TLS_WORKER.md)已完成真实数据库、Worker、Agent 和 Nginx 的首次发布、换证书、丢失回复恢复和停用。[API 和页面](WEBSITE_TLS_API_UI.md)已另行测试；新版完整包、真实登录业务、在线与无网卡离线安装、实体工作站，以及信任、吊销和自动续期仍待完成。
