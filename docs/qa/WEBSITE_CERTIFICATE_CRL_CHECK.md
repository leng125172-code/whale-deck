# 网站证书吊销检查

在“网站 → 查看证书”里点“联网检查吊销状态”，确认后面板才会访问证书中的分发地址。打开详情和“检查本机信任”都不会触发下载。如果证书链不受面板服务信任，检查会在下载前停止。已有缓存明确显示撤销时直接返回已撤销。

服务只检查系统实际构建的路径，跳过根证书。任何一级确认撤销，整条路径都显示已撤销。只有每一级都拿到有效完整列表，且目标序列号都未列出，才会显示未列出。其他情况显示未知。结果只针对这次检查，不核对网站域名，也不改变发布策略。

每级选择一个完整 URI，优先 HTTPS。只支持默认端口的 HTTP 和 HTTPS。遇到分区、间接签发、增量或其他不支持的格式，无法确定状态。下载不跟随跳转，不使用代理、Cookie 或凭据。解析结果含私网或受限地址时拒绝连接，连接时直接使用通过检查的 IP。地址限制参考 [IANA IPv4](https://www.iana.org/assignments/iana-ipv4-special-registry) 和 [IPv6 特殊用途登记表](https://www.iana.org/assignments/iana-ipv6-special-registry)。

每个面板服务最多同时下载两份列表，连接限 3 秒，单次下载含等待限 8 秒，整条路径的下载限 20 秒。响应超过 8 MiB、带有内容编码或返回非 200 状态时拒绝使用。未设置自动下载或定期任务。

## 公开材料核验

`WebsiteCertificateCrlCheck`，用于核验一份完整、由证书直接签发者签名的 DER 吊销列表（CRL）。它接收公开证书和列表字节，不联网、不读取私钥，也不修改系统信任库。下载由独立服务负责。

组件分别验证证书和 CRL 的签名，检查签发者名称、CA 及签名用途、更新日期、Authority Key Identifier、CRL 编号和序列号。结果有三种：

| 结果 | 含义 |
| --- | --- |
| `NotListed` | 证书序列号不在这份有效列表中；不表示整条证书链受信任 |
| `Revoked` | 这份有效列表列出了该证书 |
| `Unknown` | 材料无效、过期或超出当前支持范围，不给出未撤销结论 |

当前支持 v2 完整列表、RSA PKCS#1 或 ECDSA 配合 SHA-256/384/512。RSA-PSS、增量、分片、间接列表、需要增量处理的目标证书和未知关键扩展返回 `Unknown`。列表限 8 MiB、10 万条记录，扩展最多 64 个；取消请求会继续抛出取消异常。签名有效也不能跳过范围检查，否则分片中没有某个序列号会被误读为未撤销。字段和适用范围参考 [RFC 5280 第 5 节及第 6.3 节](https://www.rfc-editor.org/rfc/rfc5280.html#section-5)。

## 实际测试

2026-12-15，新增 51 项单测通过，覆盖有效签名、撤销命中、高位序列号、错误密钥、篡改、时间、用途、扩展、重复记录、取消和容量边界。10 万条列表可核验，10 万零一条拒绝；超限、负数或零序列号及不支持的列表范围均未返回 `NotListed`。

[独立测试程序](../../deploy/validation/CertificateCrlCheckProbe/Program.cs)在内存中生成 RSA 和 ECDSA 测试密钥，只输出公开证书和 CRL。[检查脚本](../../deploy/validation/validate_certificate_crl_native.py)再调用系统 OpenSSL 核对十二项：两种密钥各有未列出、已撤销、CRL 签名篡改、CRL 过期、错误签发密钥和证书签名篡改。十二项结果一致；正常返回 0，撤销和异常样本均验证失败，撤销样本明确返回 `certificate revoked`。

本次 OpenSSL 为 3.5.5。十三份 `strace` 网络记录没有 IPv4/IPv6 套接字，未写入私钥或宿主信任库。源码、测试二进制及公开样本校验值和原始输出保存在私有目录 `certificate-crl-native._c1adffg`。测试使用当前用户进程，未安装或修改系统软件，也没有重跑旧安装实例。

全量后端单测 6,811 项通过、零跳过，原 6,760 项名称全部保留；集成回归 1,339 项通过，66 项需专用依赖而跳过。解决方案构建零警告、零错误。独立核对确认原生测试与全量单测使用的 Application、Domain 程序集相同。

可在含 .NET 10、OpenSSL 和 strace 的 Linux 环境重复执行：

```bash
dotnet publish deploy/validation/CertificateCrlCheckProbe/CertificateCrlCheckProbe.csproj \
  --configuration Release --output "$crl_probe_dir"
python3 deploy/validation/validate_certificate_crl_native.py \
  --publish-dir "$crl_probe_dir" --output-parent "$crl_results_parent"
```

`crl_results_parent` 需预先存在；脚本在其中创建私有测试目录。CI 已加入独立工作流，要求十二项实际执行并保存原始输出，不接受跳过。

首轮为 30 项通过、2 项失败：测试用的另一个高位序列号遗漏了正整数前导字节，组件按负数拒绝。补上测试字节后 32 项通过，输入检查未放宽。容量测试首次构建因集合类命名的 CA1711 规则失败，改名后通过。原 TRX 和构建日志保留在私有 `crl-validation` 目录。

## 路径和传输测试

三级证书链用进程独立的临时根和内存中的签名列表测试。6 个场景覆盖全部未列出、叶证书撤销、中间证书撤销、下载失败、下载失败同时上级撤销，以及第二次下载前撤权。首次在运行中设置根证书时正常样本未通过，改由父进程在启动前指定根文件后通过。

26 项传输测试包括混合地址拒绝、URL 限制和本机 Kestrel 实际响应。首次测试宿主沿用了面板的域名限制，7 项请求未到达处理程序。仅为测试宿主配置测试域名后通过。HTTP 测试替换域名解析与连接目标，使用自有回环服务。路径和 HTTP 分开验证，尚未验证公网 CA、安装后的登录操作或发布时拒绝已撤销证书。

接口专项 11 项通过。独立 PostgreSQL 回归 69 项通过，零跳过。前端 30 项相关单测、类型、lint、生产构建通过。Chrome 生产预览用受控接口数据检查 17 项，包括取消后不发请求、确认后携带 CSRF 和版本、三种结果显示。首次类型检查发现 Object.hasOwn 与编译目标不兼容、状态字段未判定类型，修正后通过。前端与真实公网 CA 的联合测试仍待完成。
