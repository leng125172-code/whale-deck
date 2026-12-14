# 网站证书：导入与检查

证书目前只做了 Application 层的内存处理。可以导入证书和匹配的私钥，生成自签名证书，读取公开信息，检查域名及有效期。尚无管理 API、页面、加密保存、站点绑定、续期或 ACME；P3-03 仍未完成。

代码见 [WebsiteCertificateMaterial.cs](../../src/WhaleDeck.Application/Sites/WebsiteCertificateMaterial.cs)，测试见 [WebsiteCertificateMaterialTests.cs](../../tests/WhaleDeck.UnitTests/Application/WebsiteCertificateMaterialTests.cs)。

导入接受 PEM 证书链和一把未加密的 RSA 或 EC 私钥。最多 16 张证书，证书文本最多 1 MiB，私钥文本最多 16 KiB。密钥须匹配，RSA 限 2048–8192 位，EC 限 P-256、P-384 和 P-521。重复证书、顺序不符、叶证书为 CA 或用途不符均拒绝。加密 PEM 和 PFX 暂不支持。

自签名可选 RSA-2048/3072、ECDSA P-256/P-384，有效期 1–825 天。域名按 IDNA 规范化，也可使用明确的 IPv4/IPv6 地址。域名检查使用 SAN，不回退到 CN；通配符只匹配一层。过期、尚未生效或域名不匹配时返回固定错误码。

导入成功只说明材料可读取、私钥匹配及结构检查通过。证书链的签名、吊销和受信任状态尚未验证，`TrustValidated` 保持 `false`。不会联网下载证书、修改系统信任库或决定谁有权绑定站点。

JSON 仅包含公开信息，异常不附带原始输入或私钥。服务端可导出 PKCS#8 字节供后续加密保存，调用者用完须清零；这个方法不提供浏览器下载接口。

29 条证书测试全部通过，完整后端单测共 6,653 条通过、零跳过。覆盖四种生成算法、导入往返、名称规范化、过期、错误用途、弱密钥、格式和长度限制、私钥不匹配，以及释放对象后的行为。真实 TLS 探针另用临时测试 CA，在回环地址完成 RSA/ECDSA 的域名、IP 通信和错误域名拒绝，共六项通过；客户端只信任该临时 CA，没有修改系统信任库。这是 TLS 组件测试，尚未部署网站 HTTPS。

首轮编译遇到分析器错误，修正了常量属性的写法。首轮 TLS 探针因拒绝连接后未关闭客户端而超时，保留退出 134；修正探针的关闭顺序后通过，15 秒超时未调整。首次完整单测使用仓库外输出目录，三个旧测试因此找不到相对路径下的 Python 文件，结果为 6650 通过、3 失败；该记录保留。随后使用仓库常规输出目录，完整 6,653 条通过，测试进程退出 0，原三个测试未修改。

私有原始记录为 `certificate-material-{first,second,third,full-unit}.log`、`certificate-material-standard-full-unit.log`、`certificate-native-tls-{first,second}.log` 和 `certificate-native-tls-second.json`。

实现采用 .NET 的 [PEM 导入](https://learn.microsoft.com/en-us/dotnet/api/system.security.cryptography.x509certificates.x509certificate2.createfrompem?view=net-10.0)与 [SAN 域名匹配](https://learn.microsoft.com/en-us/dotnet/api/system.security.cryptography.x509certificates.x509certificate2.matcheshostname?view=net-10.0)，另加输入及资源限制。下一步接入保存、授权、审计和管理页面，再测试网站绑定、更新与故障恢复。
