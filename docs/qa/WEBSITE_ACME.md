# ACME 签发测试

开发版已有手动申请入口。[ACME 客户端](../../src/WhaleDeck.Infrastructure/Sites/WebsiteAcmeClient.cs)通过隔离环境里的 Pebble 取得了测试证书。尚未向公网签发机构下单。自动续期还没有接入。

## 手动申请与域名验证

1. 在草稿中选用 HTTP 80 端口，填写域名并开启 HTTP-01，保存后发布。确保域名指向这台主机，签发机构能访问 80 端口。
2. 在网站详情中查询 Let’s Encrypt 条款，选择域名并确认申请。只会列出已发布的域名。要替换正在使用的证书，可以勾选对应版本。
3. 在证书区找到签发订单，点“验证域名并签发”。看到“等待后台验证”或“正在验证域名”后，可以关闭页面。稍后点“刷新订单”看结果。请保留登录状态。
4. 签发成功后，确认保存。要让网站开始使用新证书，请选择新版本并重新发布。

如果提交时没收到结果，不要换编号反复申请。只要原订单还在提交或等待签发，同一账号为同一网站、同一组域名再次下单会被拒绝。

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
| `Issued` | 已签发，等待管理员保存到证书库。 |
| `Stored` | 证书已入库。订单不再保留网站私钥、证书链和签发服务的订单地址。 |

数据库事务不包含对签发服务的 HTTP 请求。账户和订单按用户串行写入，审计记录随事务提交。相同请求编号不能改用别的域名、网站、发布版本或证书版本。同一用户同一证书同时只能有一份未完成的申请。

继续验证时，处理进程取得 12 分钟的独占执行权。正常失败时会尝试提前释放。进程突然退出后，其他进程要等到期才能接手。签发客户端单次执行最多 10 分钟。数据库里有账户或订单时，降级迁移会拒绝删除这两张表。

## 关闭页面后如何查看结果

[后台服务](../../src/WhaleDeck.Api/Sites/WebsiteAcmeBackgroundService.cs)在 API 进程内运行。管理员点“验证域名并签发”后，API 先把这次确认加密写入原订单，再返回 202。确认里有登录绑定、主机和网站配置版本，后台不会保存浏览器的 Cookie、访问令牌或管理员权限。

| 页面状态 | 接下来怎么做 |
| --- | --- |
| 等待后台验证 | 可以关掉页面。30 分钟内没有开始处理或恢复，需重新确认。 |
| 正在验证域名 | 等待签发机构访问网站。退出登录、失去管理权限或网站配置改变后，后台会在复核时停止。 |
| 验证或签发未完成 | 检查登录状态、网站配置和域名解析。问题解决后，用原订单重试。 |
| 已签发，待保存 | 核对域名和要替换的证书版本，再保存。 |

[订单存储](../../src/WhaleDeck.Infrastructure/Persistence/WebsiteAcmeOrders.Verification.cs)只允许一个处理进程持有执行权。服务正常退出时把未完成任务放回队列。进程意外退出后，其他进程须等原来的执行权到期，随后重新核对登录状态、管理权限、主机和网站版本。成功或失败后清除本次确认，保留订单。待处理的任务会阻止数据库退回到不支持后台验证的版本。

## 保存已签发证书

在网站页点击“查看签发订单”。选中已签发的订单后，检查域名和要替换的证书版本，填写证书名称，再点击“确认保存证书”。如果提交后没有收到结果，请刷新订单。已保存的订单不能再次导入。要把新证书用到网站上，还需编辑并发布网站草稿。

[订单接口](../../src/WhaleDeck.Api/Controllers/WebsiteAcmeController.cs)只允许当前管理员查看本人的订单。保存时，[服务端](../../src/WhaleDeck.Infrastructure/Persistence/WebsiteAcmeOrders.Storage.cs)核对主机、网站归属、已发布版本、HTTP-01 设置及域名。主机正在发布、证书已被替换或停用验证时，保存会失败。

网站密钥按证书编号、版本和公开内容摘要重新加密。证书、回执、审计和订单状态一起提交，同时清除订单内临时保存的网站密钥和证书链。若提交前管理员失去权限，事务回滚，原订单仍可处理。账户密钥单独保存，供以后的申请使用。

## 网站如何响应验证请求

开发版默认关闭 HTTP-01。只有管理员在草稿中勾选并发布后，网站才会为 `/.well-known/acme-challenge/` 预留路径。所选地址必须能用 HTTP 监听 80 端口，不能是回环地址。同一地址和端口不能同时选作 HTTPS。旧版草稿不含这个字段，重新读取时仍保持关闭。

Nginx 将验证请求转发到本机专用的 Unix 套接字，不从网站目录读取文件。临时响应程序只接受对应网站、发布配置、域名和令牌的 GET 或 HEAD 请求。验证取消、结束或超过 10 分钟后，原路径返回 404。

[申请服务](../../src/WhaleDeck.Application/Sites/WebsiteAcmeRoute.cs)核对登录、网站归属、证书目标版本和已发布的域名。API 通过 [Agent 的私有接口](../../src/WhaleDeck.Agent/Services/WebsitePublicationGrpcService.Http01.cs)请求临时响应。Agent 依据已登记的端口重新生成配置，核对当前版本。签发账户和网站私钥留在 API 端。

每次授权最长 40 秒。等待签发结果时，客户端重新检查权限并延长验证时间，累计最多 10 分钟。结束验证时主动关闭。若连接中断，Agent 会自行停止响应。重新提交验证不能复用已经失效的授权。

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

[测试代码](../../tests/WhaleDeck.IntegrationTests/NativeWebsiteAcmeStorageTests.cs)先从 `20261215081141_WebsiteCertificateRevocations` 依次应用 `20261215092342_WebsiteAcmeOrders`、`20261215101004_WebsiteAcmeCertificateStorage` 和 `20261215110914_WebsiteAcmeVerification`，核对 EF 模型和数据库迁移。测试进程共用临时密钥环和独立 PostgreSQL 实例。

1. 第一个进程提交订单，拿到签发服务的订单地址，提交验证任务。此时尝试降级，数据库会拒绝移除队列字段。
2. 第二个进程读回订单，取得执行权，在准备好测试挑战后直接退出，不运行清理代码。测试脚本核对退出前的标记。日志里的 `Test Run Aborted` 来自这次故意中断。
3. 新进程立即尝试继续，被拒绝。将订单存储的测试时钟推进 13 分钟后，再模拟一次撤权。确认挑战和执行权都释放后重新验证，Pebble 实际访问两个域名并签发证书。
4. 关闭 Pebble 后再启动一个进程，从数据库读取已签发的证书，核对原指纹和私钥。此时没有再发布挑战。

其他账号看不到原订单，换一套密钥环也无法解密。修改已提交请求的网站版本会被拒绝。另用测试客户端模拟下单后响应丢失，重复提交原请求只返回 `Submitting`，换个编号申请同一张证书也会被拒绝。降级时数据库拒绝删除已有账户和订单。

测试目录 `website-acme.9u_lgpfw` 保存了实际输出和校验值。正常签发、提交、接手签发、关闭签发服务后读取共四项通过。故意退出单独核对，未计入通过数。协议、网站接口及吊销列表下载回归 105 项通过，另有 69 项独立 PostgreSQL 网站及证书回归通过，均无跳过。测试使用受控身份，尚未验证真实登录和安装包重启。

## Nginx 与 Pebble 联调

在上面的构建步骤后，使用同一份 Pebble 和本地已有的 `nginx@sha256:5616878291a2eed594aee8db4dade5878cf7edcb475e59193904b198d9b830de` 运行。

```bash
python3 deploy/validation/validate_website_http01_native.py --pebble "$lab/pebble" \
  --sdk-image sha256:0d99ebf1ccad15037b5c98c9fe8979d6b8dbac23812feae2277a0b277b5c5ffa \
  --postgres-image sha256:74935e72241653ca55e0414067e6d8763aceb8a810eb51b452253ec3dcfc4336 \
  --output-parent "$lab"
```

[联调脚本](../../deploy/validation/validate_website_http01_native.py)让Nginx 和测试进程共用无外网的网络环境，没有绑定宿主机端口。测试将网站的 80 端口映射到容器内的 20000 端口。Pebble 通过这个端口访问 Nginx，验证两个域名并签发测试证书。

测试目录 `website-http01.rxiqnsku` 记录了以下结果。

- 验证期间首页正常。错误域名、其他网站、其他端口、错误令牌和带查询参数的请求都返回 404。网站目录里的同名文件没有被读取或改写。
- 同时启动第二个验证会失败。取消、释放或启动时复核未通过，原路径都返回 404。随后可以正常签发。
- 测试使用实际生成的站点配置和独立的 Nginx 主配置。授权回调由测试提供，尚未验证正式登录、后台任务或公网域名。

第一次编译测试时漏标 Linux 平台限制，补上后重新构建通过。网站相关的 320 项后端单测和 84 项前端单测通过。浏览器用模拟接口运行了 22 项网站和 HTTPS 测试，包括保存、重新打开和关闭 HTTP-01。

第一次 PostgreSQL 回归有 68 项通过，1 项失败。新增的读写测试在降级后执行，旧表没有 `certificate_id`，报错 `42703`。已将读写测试移到降级之前，保留降级拒绝和历史数据检查。换用新数据库后 69 项全部通过，无跳过。已核对关闭后的当前草稿和开启时的历史版本。

### 面板接口、Agent 和 Nginx 联调

测试目录 `website-http01.41yk3zxc` 使用上面的脚本。第三个容器运行独立 PostgreSQL，只允许通过本次测试的 Unix 套接字连接。[测试代码](../../tests/WhaleDeck.IntegrationTests/Api/WebsiteHttpTests.Http01.cs)用受控登录身份通过 Kestrel 下单。错误的网站版本、未发布的域名和未确认的申请都没有生成订单。模拟页面重载后，改用新编号重复申请相同域名也被拒绝。

签发时，API 通过 Unix 套接字调用 Agent 的 gRPC 服务，经过对端身份与请求授权检查。两个域名各开启一次临时响应，Pebble 访问 Nginx 后签发，证书入库时两个域名均与原订单一致。再次查询签发结果没有重新开启验证。整个过程没有更改网站配置。

另验了三种中断。已有挑战时开启另一个挑战不会覆盖原响应。主机登记失效后，下一次续期失败，原路径返回 404。停止续期并实际等待 42 秒后，原路径也返回 404。旧请求无法恢复，新的验证可正常启停。

测试使用真实的 API、数据库、私有连接和 Nginx。主机登记、能力声明、网站发布回执和登录身份由测试提供，未覆盖已安装 Agent 的 Docker 登记流程。浏览器另用模拟接口检查页面操作。

## 入库和重复提交测试

[跨进程测试](../../tests/WhaleDeck.IntegrationTests/NativeWebsiteAcmeStorageTests.cs)在恢复阶段停止 Pebble，使用独立 PostgreSQL 数据库。将带有已签发订单的数据库退到入库功能之前的版本，再升级，取回的证书指纹与原来一致。网站只有草稿、运行环境缺少 HTTPS 支持或停用任务排队时，入库均被拒绝。数据库写入后、提交前模拟撤权，证书和回执都没有留下，订单仍为 `Issued`。

[Kestrel 接口测试](../../tests/WhaleDeck.IntegrationTests/Api/WebsiteHttpTests.Acme.cs)用同一个登录会话同时提交两次保存请求。一次写入，另一次读回原结果。再次提交仍只有一个证书版本和一条保存记录。错误的订单编号、未确认的请求、缺少防伪令牌、版本不符和其他用户的请求均未写入。删除证书后，证书库不再保留私钥，原订单也无法取回它。

测试使用受控登录身份、主机配置和发布回执。浏览器用模拟接口检查确认保存、响应丢失和重新查询。尚未在新安装包上用 Authentik 账号完成整个流程。

本机复跑了[独立 CI 工作流](../../.github/workflows/website-acme-native.yml)中的两组测试，用的是已下载并校验过的镜像和 Pebble 压缩包。签发和入库记录在 `website-acme.540s7dwg`，Nginx 验证记录在 `website-http01.ehtoxeur`。另跑了 320 项后端单测、79 项协议和网站接口测试、69 项 PostgreSQL 回归、84 项前端单测及 44 项浏览器测试，均通过。几组测试有重叠。

### 排查记录

- 手动申请首次构建时，联调代码已经引用了新测试入口，测试方法还没有加入，报 `CS0117`。补齐方法后重新构建通过。
- 新增的两个浏览器用例发现，取消勾选一个域名后请求仍含两个域名。组件缺少 `ElCheckboxGroup` 导入。修复后，改变选择会清除条款确认。测试同时核对复选框、确认状态和发出的域名列表。原用例使用模拟接口，没有向公网发送申请。

- 第一次入库测试在发布前报 `FILES_ACTOR_INVALID`。测试身份用了小写字符串，改用 `BffSessionValidation.Binding` 生成会话标识后通过。
- 页面测试最初在解析多行点击表达式时失败。把逻辑移到组件方法后，类型检查又发现当前编译目标不含 `Object.hasOwn`。改用现有的属性检查方法，保留原编译目标。
- `e6e96809` 的独立 TLS 测试编译失败。本地复现 `CS0103`，该测试只编译网站配置相关文件。将端口判断移到共用的监听配置后，10 次请求和 6 次拒绝检查通过，换证和重启均正常。

## 手动签发接口回归（12d8d8ff）

后端单测 6,831 项通过，常规集成测试 1,388 项通过、69 项跳过。按测试名称核对，跳过的网站测试中有 7 项在独立 PostgreSQL 环境运行，3 项在 Pebble 或 Nginx 专项中运行。其余跳过项未计入通过数。

独立 PostgreSQL 回归 69 项通过，记录在 `website-certificates-native.gbb4w_c0`。跨进程恢复、并发保存和撤权回滚通过，记录在 `website-acme.d74l7vrr`。前端网站单测 84 项、模拟接口浏览器测试 46 项通过。面板网关的 Nginx 配置在隔离容器中通过语法检查，未验证已安装网关的长连接。

## 后台验证测试

在 `website-http01.zsw6j8tb` 中，[面板接口测试](../../tests/WhaleDeck.IntegrationTests/Api/WebsiteHttpTests.Http01.cs)先提交同一验证请求两次，再用同步接口抢同一单。两次提交返回 202，同步请求返回 409。两个独立的数据库上下文同时领取任务，只有一个拿到执行权。中断后重新领取，旧进程的失败回执没有改写新任务。

管理员被撤权和提交者退出登录时，Agent 都没有开放验证路径。同一账号的另一个有效会话也无法延续原来的确认。重新确认后，由 API 后台服务启动验证，Pebble 通过 Nginx 访问两个域名并签发测试证书。签发完成后，数据库不再保留本次验证的登录绑定。

`website-acme.bknst3gk` 验证了跨进程恢复和数据库降级保护。第一次运行到核对审计记录时失败，旧断言预期 4 条，实际 8 条。新测试逐项核对原有的账户、提交、订单和签发事件，以及排队、两次领取和一次验证失败。执行权过期通过推进测试时钟验证，未实际等待 12 分钟。

测试用真实 PostgreSQL、私有 gRPC 和 HTTP 请求。登录会话、管理员权限和主机登记由测试提供。浏览器使用模拟接口，覆盖收起后重看、签发失败后重试和保存入口。生成数据库迁移时遇到 `IDE0161`、`CA1861`，日志调用遇到 `CA1848`。改用文件范围命名空间、集合表达式和 `LoggerMessage` 后构建通过。

这次后端单测通过 6,831 项，常规集成测试通过 1,388 项、跳过 69 项。独立 PostgreSQL 回归通过 69 项（`website-certificates-native.cyuoxdbo`），范围与常规集成测试跳过的项目不同。前端单测通过 84 项，生产构建的浏览器测试通过 46 项。

## 还缺什么

提交申请时仍需等待签发机构返回订单地址。提交结果不明时的人工核对、旧订单清理和续期调度还没做。新版安装包需要用实际登录和已登记的主机再跑一遍。自动换证还需验证发布失败后的恢复。没有获授权的公网域名时，不改现有 HTTP 入口，也不向公网提交订单。
