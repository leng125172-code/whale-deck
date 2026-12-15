# 吊销列表核验组件

新增 `WebsiteCertificateCrlCheck`，用于核验一份完整、由证书直接签发者签名的 DER 吊销列表（CRL）。它接收公开证书和列表字节，不联网、不读取私钥，也不修改系统信任库。尚未接入网络获取、API 或页面，不能把这项组件测试算作联网吊销完成。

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

## 下一步

接入受控网络获取和整条受信任路径的吊销检查，再接 API、页面与准确发布包的实际操作。证书中附带的 URL 目前仍不自动访问；标准 ACME、续期、提醒和完整 P3-03 验收继续。
