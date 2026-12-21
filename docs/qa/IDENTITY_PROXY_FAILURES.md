# 登录时出现 5xx

这项日志在 `58931970` 打包后加入。使用新版本时，在安装主机上查看最近 15 分钟的登录入口错误。

```bash
sudo docker logs --since 15m --tail 200 whaledeck-gateway 2>/dev/null |
  jq -R 'fromjson? | select(.event == "identity_proxy_failure")'
```

`timestamp` 是请求结束时的 Unix 时间，单位为秒，保留到毫秒。`operation=flow` 表示 Authentik 登录流程接口，其他路径只标为 `other`。先看浏览器收到的 `status`，再看 `upstreamStatus` 和 `headerSeconds`。

- 如果两边都是 503，且 `headerSeconds` 有数字，说明网关收到了上游响应头。按同一时间查看 Authentik 服务状态和依赖的健康检查。
- 如果 `headerSeconds` 是 `-`，网关没有收到完整的上游响应头。即使 `upstreamStatus` 有数字，也不能据此认定 Authentik 返回了这个状态。先检查服务有没有重启、容器网络能否解析服务名。
- `seconds` 是网关处理请求的总时长，`connectSeconds` 是连接上游的耗时，`responseSeconds` 是等待并接收响应的耗时，单位均为秒。

日志只覆盖登录入口的 5xx。正常请求和 4xx 不写入这条日志。记录中没有完整路径、查询串、客户端地址、请求头或正文。容器沿用 Compose 的本地日志轮换配置，每个文件最多 10 MiB，保留 5 个文件。

## 2026-12-21 测试记录

[安装后的第二个测试账号登录失败](../PORTABLE_HOST_INSTALLATION.md#cb60115c-安装包)。两次提交账号标识均收到 HTTP 503。该版本缺少上游耗时记录，原因还未查明。

执行 `python3 -IB deploy/validation/validate_identity_proxy_logs.py`。用仓库指定的 Nginx 镜像启动无外部网络的临时容器。先检查原配置，再用同一容器内的测试服务返回指定状态码。

200、204 和 401 没有写日志。上游返回 500、503 时记录了响应头耗时，连接未监听的端口时网关返回 502，响应头耗时为 `-`。标准输出和标准错误均未出现写入测试路径、查询串、Cookie、认证头、来源页和请求正文的标记。此测试未连接实际 Authentik 服务。

### 虚拟机里的登录错误

测试机在重启前和清理前各检查一次网关日志。每次只读本次开机后最近 30 分钟内的最后 200 行，最多 256 KiB。串口只保留错误次数和最近 6 次的时间、请求类别、状态码与耗时。采集失败不阻止关机，但验收会失败。

两次记录都要齐全。读满 200 行或发现任何登录代理 5xx 时，验收不通过。采集和校验的 7 项测试已通过，尚待安装后的浏览器实测。此前两次 503 的原因仍未查明。
