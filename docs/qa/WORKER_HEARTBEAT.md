# Worker 心跳停止时怎么查

先看 Worker 容器的健康状态，再对照最后一次心跳、资源发现时间和容器指标时间。主循环完成后才写心跳。其他后台任务仍在运行时，容器进程可能还在，主循环却已停住。

```sh
docker compose ps worker
docker compose exec -T worker dotnet WhaleDeck.Worker.dll --health-check
docker compose logs --since 30m worker | grep -E 'WORKER_CYCLE_(SLOW|FAILED)'
```

健康检查退出码 0 表示最近 45 秒内有心跳。新版日志中，`WORKER_CYCLE_SLOW` 记录本轮运行到第 45 秒时所在的步骤，每轮最多一次。`WORKER_CYCLE_FAILED` 记录失败步骤和异常类型，每分钟最多一次。判断超时原因还要对照 Agent 和数据库当时的状态。

| 步骤 | 检查位置 |
| --- | --- |
| ReadContainers、ReadDatabases、ReadApplications、ReadSystemdUnits | Agent 的容器、数据库、应用和系统服务查询 |
| ReadContainerUsage、ReadDockerEvents | 容器用量和事件采集 |
| SaveManagedResources、SaveContainerMetrics、SaveDockerEvents | PostgreSQL 写入和锁等待 |
| DispatchOutbox、ReconcileAgentOperations | 待派发消息、Agent 任务及租约 |
| ApplyRollups、ApplyRetention | 指标聚合和过期数据清理 |

六项只读查询各限时 20 秒。超时后请求取消，等原调用退出才开始下一轮。四类资源全部读完才更新数据库。写入变慢只告警，不能据此重新提交操作。

## 2026 年 12 月 22 日工作站恢复记录

工作站运行的是 `6e4636f5`。心跳、容器发现、指标和 Docker 事件都停在 12 月 19 日 14:14。旧日志没有记录停在哪一步，原因还未确认。

确认没有待派发消息、启用的计划和备份策略后，只重启了原 Worker 容器。三次心跳持续更新，网关 14 次检查均返回 200。资源发现、指标和 Docker 事件重新写入。等待人工处理的退役任务和工作流前后相同。

新版在独立 PostgreSQL 17 上测过最后一项查询超时、保留原记录、下一轮恢复更新。另测了慢写入不重放、超时取消和迟到结果。工作站这次恢复没有部署新版。
