# ACME 签发测试

[ACME 客户端](../../src/WhaleDeck.Infrastructure/Sites/WebsiteAcmeClient.cs)已在隔离环境中取得测试证书。面板还不能替你向公网申请或自动续期。现有网站继续用原来的证书，换证仍需手动发布。

## 客户端负责什么

客户端按 [RFC 8555](https://datatracker.ietf.org/doc/html/rfc8555) 处理账户、订单、HTTP-01 验证、签名请求和证书下载。一个订单可包含 1 至 16 个明确的 DNS 名称。国际化域名先转换为 ASCII。通配符、IP 地址、重复域名和只有一段的主机名会被拒绝。

正式目录固定为 Let’s Encrypt 的 HTTPS 地址。创建订单前，调用方须提供已同意的条款地址。条款发生变化时停止下单。账户密钥和网站密钥必须分开使用，均采用 ECDSA P-256。请求用 ES256 签名，遇到 `badNonce` 最多尝试四次。客户端不跟随重定向，不接受其他来源的订单或挑战地址。每次发送签名请求前都会重新调用授权检查。

订单创建和完成分开调用。恢复时使用原账户、原订单地址和原网站密钥。客户端先查询签发服务的订单状态，已签发的订单可直接取回证书。域名验证结束或抛出异常时，客户端释放本次挑战。返回证书前检查系统信任、证书有效期、域名清单和密钥匹配情况。

## 重启后如何继续

[订单存储](../../src/WhaleDeck.Infrastructure/Persistence/WebsiteAcmeOrders.cs)通过 ASP.NET Core Data Protection 保护账户密钥、网站密钥、申请参数、签发服务返回的地址和证书链。每个用户在同一签发服务下复用自己的账户密钥，网站密钥按订单生成。恢复时需要同一个应用的密钥环和 PostgreSQL 数据。只恢复数据库，无法打开原订单。

| 数据库状态 | 继续处理的方式 |
| --- | --- |
| `Submitting` | 已保存请求，签发服务可能已收到订单。没有订单地址，不能自动再下单。 |
| `Ordered` | 用原账户和订单地址查询签发状态，继续验证或下载。 |
| `Issued` | 从数据库取回证书和匹配的私钥。这个状态只表示已经取得证书，网站可能还在使用旧版。 |

数据库事务不包含对签发服务的 HTTP 请求。账户和订单按用户串行写入，审计记录随事务提交。相同请求编号不能改用别的域名、网站、发布版本或证书版本。同一用户同一证书同时只能有一份未完成的申请。

继续验证时，处理进程取得 12 分钟的独占执行权。正常失败时会尝试提前释放。进程突然退出后，其他进程要等到期才能接手。签发客户端单次执行最多 10 分钟。数据库里有账户或订单时，降级迁移会拒绝删除这两张表。

## 如何重现

测试使用 [Pebble v2.10.3](https://github.com/letsencrypt/pebble/releases/tag/v2.10.3)。在 Linux amd64 上准备 .NET 10 SDK 和已下载的 SDK、PostgreSQL 18 容器镜像。以普通用户在仓库根目录运行，测试目录只用于此次验收。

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
  --postgres-image sha256:74935e72241653ca55e0414067e6d8763aceb8a810eb51b452253ec3dcfc4336 \
  --output-parent "$lab"
```

[测试脚本](../../deploy/validation/validate_website_acme_native.py)核对 Pebble 可执行文件的 SHA-256，在无外网的容器中运行测试。两个 `.test` 名称只在容器内指向回环地址。签发服务通过 HTTP 访问 Kestrel 的 5002 端口。数据库使用另一个无网络的容器，只通过本次测试的 Unix 套接字通信。省略 `--postgres-image` 只测签发协议，不测跨进程恢复。测试信任库和服务密钥保存在容器的临时文件系统中，不修改宿主机信任库、DNS 或网站监听配置。

## 2026-12-15 联调记录

首次请求目录时缺少 User-Agent，Pebble 返回 HTTP 400。补充客户端标识后，目录请求通过。Pebble 使用固定的内嵌测试条款，只有回环测试目录接受这段文本。

之后的域名验证失败。增加请求计数后发现挑战处理程序没有收到任何请求。测试服务器沿用了面板的主机名限制。只为测试服务器配置两个测试域名后，两个名称都完成验证。

[隔离测试](../../tests/WhaleDeck.IntegrationTests/NativeWebsiteAcmeTests.cs)在发布挑战后模拟撤权，确认临时挑战已清理。随后换一个客户端实例继续原订单，拿到证书。再次读取该订单返回相同的证书指纹。用原账户和新网站密钥创建第二个订单，返回不同指纹。最后让测试网站故意返回错误的挑战内容，Pebble 拒绝签发，临时挑战也已清理。

[协议测试](../../tests/WhaleDeck.IntegrationTests/WebsiteAcmeProtocolTests.cs)覆盖签名、请求地址、随机数重试、限流、条款变化、域名不符和重复 JSON 字段。它使用受控响应，和 Pebble 的实际签发测试分别记录。

证书单测 140 项通过。协议、网站 HTTP 和吊销列表下载服务合计 105 项通过，其中 ACME 协议测试 23 项。另在容器中单独运行 Pebble 联调，1 项通过，未跳过。该次测试记录保存在本地目录 `website-acme._0yis5hu`。

## 跨进程恢复测试

[测试代码](../../tests/WhaleDeck.IntegrationTests/NativeWebsiteAcmeStorageTests.cs)先从 `20261215081141_WebsiteCertificateRevocations` 升级到 `20261215092342_WebsiteAcmeOrders`，核对 EF 模型和数据库迁移。测试进程共用临时密钥环和独立 PostgreSQL 实例。

1. 第一个进程提交订单，拿到签发服务的订单地址，提交数据库事务后退出。
2. 第二个进程读回订单，取得执行权，在准备好测试挑战后直接退出，不运行清理代码。测试脚本核对退出前的标记。日志里的 `Test Run Aborted` 来自这次故意中断。
3. 新进程立即尝试继续，被拒绝。将订单存储的测试时钟推进 13 分钟后，再模拟一次撤权。确认挑战和执行权都释放后重新验证，Pebble 实际访问两个域名并签发证书。
4. 关闭 Pebble 后再启动一个进程，从数据库读取已签发的证书，核对原指纹和私钥。此时没有再发布挑战。

其他账号看不到原订单，换一套密钥环也无法解密。修改已提交请求的网站版本会被拒绝。另用测试客户端模拟下单后响应丢失，重复提交原请求只返回 `Submitting`，换个编号申请同一张证书也会被拒绝。降级时数据库拒绝删除已有账户和订单。

测试目录 `website-acme.9u_lgpfw` 保存了实际输出和校验值。正常签发、提交、接手签发、关闭签发服务后读取共四项通过。故意退出单独核对，未计入通过数。协议、网站接口及吊销列表下载回归 105 项通过，另有 69 项独立 PostgreSQL 网站及证书回归通过，均无跳过。测试使用受控身份，尚未验证真实登录和安装包重启。

## 还缺什么

正式接入还需要面板和后台任务处理申请、结果待确认时的人工核对、旧订单清理和续期调度。网站入口要核对域名归属、实际监听端口和路由，挑战失败时保留旧配置。自动换证还需验证发布失败后的恢复。没有获授权的公网域名时，不改现有 HTTP 入口，也不向公网提交订单。
