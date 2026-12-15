# ACME 签发测试

[ACME 客户端](../../src/WhaleDeck.Infrastructure/Sites/WebsiteAcmeClient.cs)已在隔离环境中取得测试证书。面板还不能替你向公网申请或自动续期。现有网站继续用原来的证书，换证仍需手动发布。

## 客户端负责什么

客户端按 [RFC 8555](https://datatracker.ietf.org/doc/html/rfc8555) 处理账户、订单、HTTP-01 验证、签名请求和证书下载。一个订单可包含 1 至 16 个明确的 DNS 名称。国际化域名先转换为 ASCII。通配符、IP 地址、重复域名和只有一段的主机名会被拒绝。

正式目录固定为 Let’s Encrypt 的 HTTPS 地址。创建订单前，调用方须提供已同意的条款地址。条款发生变化时停止下单。账户密钥和网站密钥必须分开使用，均采用 ECDSA P-256。请求用 ES256 签名，遇到 `badNonce` 最多尝试四次。客户端不跟随重定向，不接受其他来源的订单或挑战地址。每次发送签名请求前都会重新调用授权检查。

订单创建和完成分开调用。恢复时使用原账户、原订单地址和原网站密钥。客户端先查询签发服务的订单状态，已签发的订单可直接取回证书。域名验证结束或抛出异常时，客户端释放本次挑战。返回证书前检查系统信任、证书有效期、域名清单和密钥匹配情况。

## 如何重现

测试使用 [Pebble v2.10.3](https://github.com/letsencrypt/pebble/releases/tag/v2.10.3)。在 Linux amd64 上准备 .NET 10 SDK 和已下载的 SDK 容器镜像。以普通用户在仓库根目录运行，测试目录只用于此次验收。

```bash
set -eu
lab=$(mktemp -d)
curl -fsSL https://github.com/letsencrypt/pebble/releases/download/v2.10.3/pebble-linux-amd64.tar.gz -o "$lab/pebble.tar.gz"
echo "7e33cf3e426b67e9e647c44e8cc91683caa8ab331f7a99e5e27fcee291c4c7e2  $lab/pebble.tar.gz" | sha256sum -c
tar xf "$lab/pebble.tar.gz" -C "$lab" --strip-components=3 pebble-linux-amd64/linux/amd64/pebble
chmod 700 "$lab/pebble"
dotnet build tests/WhaleDeck.IntegrationTests -c Release
dotnet test tests/WhaleDeck.IntegrationTests -c Release --no-build --filter FullyQualifiedName~WebsiteAcmeProtocolTests
python3 deploy/validation/validate_website_acme_native.py --pebble "$lab/pebble" \
  --sdk-image sha256:0d99ebf1ccad15037b5c98c9fe8979d6b8dbac23812feae2277a0b277b5c5ffa \
  --output-parent "$lab"
```

[测试脚本](../../deploy/validation/validate_website_acme_native.py)核对 Pebble 可执行文件的 SHA-256，在无外网的容器中运行测试。两个 `.test` 名称只在容器内指向回环地址。签发服务通过 HTTP 访问 Kestrel 的 5002 端口。测试信任库和服务密钥保存在容器的临时文件系统中，不修改宿主机信任库、DNS 或网站监听配置。

## 2026-12-15 联调记录

首次请求目录时缺少 User-Agent，Pebble 返回 HTTP 400。补充客户端标识后，目录请求通过。Pebble 使用固定的内嵌测试条款，只有回环测试目录接受这段文本。

之后的域名验证失败。增加请求计数后发现挑战处理程序没有收到任何请求。测试服务器沿用了面板的主机名限制。只为测试服务器配置两个测试域名后，两个名称都完成验证。

[隔离测试](../../tests/WhaleDeck.IntegrationTests/NativeWebsiteAcmeTests.cs)在发布挑战后模拟撤权，确认临时挑战已清理。随后换一个客户端实例继续原订单，拿到证书。再次读取该订单返回相同的证书指纹。用原账户和新网站密钥创建第二个订单，返回不同指纹。最后让测试网站故意返回错误的挑战内容，Pebble 拒绝签发，临时挑战也已清理。

[协议测试](../../tests/WhaleDeck.IntegrationTests/WebsiteAcmeProtocolTests.cs)覆盖签名、请求地址、随机数重试、限流、条款变化、域名不符和重复 JSON 字段。它使用受控响应，和 Pebble 的实际签发测试分别记录。

证书单测 140 项通过。协议、网站 HTTP 和吊销列表下载服务合计 105 项通过，其中 ACME 协议测试 23 项。另在容器中单独运行 Pebble 联调，1 项通过，未跳过。最后一次测试记录保存在本地目录 `website-acme._0yis5hu`。

## 还缺什么

测试中的账户和订单只保留在进程内。正式接入还需要加密保存账户密钥、网站密钥和订单状态，处理进程重启、申请结果未知和续期调度。网站入口要核对域名归属、实际监听端口和路由，挑战失败时保留旧配置。自动换证还需验证发布失败后的恢复。没有获授权的公网域名时，不改现有 HTTP 入口，也不向公网提交订单。
