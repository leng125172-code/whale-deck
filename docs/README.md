# WhaleDeck 设计文档索引

查当前需求，请先看 [P0–P5 目标](GOAL_P0_P5.md)第 1 节和任务表；查已有测试和遗留问题，请看各功能的验收记录。

当前范围为 59 项主任务，包括 C# 酒馆、Vue 聊天配置和 Live2D 看板娘，以及每台主机独立安装和部署应用。酒馆另有 272 个 ST 条目、6 个 PET 类别和 16 个供应商/Live2D 子项，需要分别完成。功能已有部分实现，完整验收仍在进行。

已移出的 17 项不再实施。旧文档中的 70/76 项、HOLD 和“AI 仅调研”均为历史要求；发生冲突时，以最新目标和[单机范围](SCOPE_SINGLE_WORKSTATION.md)为准。

## 文档导航

| 文档                                                                    | 内容                                                                                        |
| ----------------------------------------------------------------------- | ------------------------------------------------------------------------------------------- |
| [Markdown冲突审计](DOCUMENT_AUDIT_2026_10_30.md)                        | 183 份文档的冲突检查、修改和历史记录                                                        |
| [SCOPE_SINGLE_WORKSTATION.md](SCOPE_SINGLE_WORKSTATION.md)              | 用户授权的单工作站精简决策、17个移出原ID、保留59项与安全底线                                |
| [GOAL_P0_P5.md](GOAL_P0_P5.md)                                          | 最新完整目标、范围变更、P0–P5 任务/依赖/完成标准                                            |
| [FEATURES.md](FEATURES.md)                                              | 产品范围、已确认决策、功能状态和边界                                                        |
| [WEBSITE_HOSTING.md](WEBSITE_HOSTING.md)                                | 网站当前功能、安装和页面测试，以及后续工作                                                  |
| [证书功能与测试](qa/WEBSITE_CERTIFICATE_MATERIAL.md)                    | PEM 导入、自签名及加密保存与管理；网站 HTTPS 绑定和自动续期待实现                           |
| [TLS 配置测试](qa/WEBSITE_TLS_CONFIGURATION.md)                         | HTTPS 配置、实际握手与换证书测试；页面发布尚未开放，私有证书传递已另行实现                  |
| [HTTPS 草稿与证书修订](qa/WEBSITE_DRAFT_TLS.md)                         | 草稿的固定证书引用、迁移与并发检查；尚未开放页面配置                                        |
| [HTTPS 签名发布计划](qa/WEBSITE_TLS_PUBLICATION_PLANS.md)               | 固定证书引用、配置摘要和计划准备；原包私有传递已实现，发布执行尚未接通                      |
| [证书加密传递与缓存](qa/WEBSITE_CERTIFICATE_DELIVERY.md)                | 短时加密包、Agent 私有文件及测试；传递 RPC 已另行测试，发布队列尚未开放                     |
| [计划中的加密证书包](qa/WEBSITE_TLS_PLAN_DELIVERY.md)                   | 计划与包同事务保存、原请求重放、迁移和拒绝路径；传递服务与 RPC 已另行测试，后台发布任务待接 |
| [过期证书包回收](qa/WEBSITE_CERTIFICATE_DELIVERY_RETENTION.md)          | 自动回收、活动任务保护、审计及实际 4096 份容量测试；实装定时运行待测                        |
| [证书私有传递 RPC](qa/WEBSITE_CERTIFICATE_STAGE_RPC.md)                 | Worker 读取原包、Agent 私有缓存和拒绝检查                            |
| [HTTPS 运行检查](qa/WEBSITE_TLS_RUNTIME_CHECKS.md)                      | 实际证书、配置版本、换证书和恢复检查                                 |
| [TLS 后台发布](qa/WEBSITE_TLS_WORKER.md) | 实际 Worker 首次发布、换证书、丢失回复恢复和停用 |
| [HTTPS API 与页面](qa/WEBSITE_TLS_API_UI.md) | 公开接口实际发布、证书与监听选择及浏览器操作；新版整包和真实登录待验收 |
| [HTTPS 候选安装包](qa/WEBSITE_TLS_RELEASE.md) | 完整包独立核对通过；在线与无网卡离线安装进行中，原 CI 计数失败及修正保留 |
| [DEVELOPMENT_WORKSPACES.md](DEVELOPMENT_WORKSPACES.md)                  | P3-13–P3-18：多语言开发空间、代码导入、远程调试/测试、报告、隔离及验收                      |
| [PAGES.md](PAGES.md)                                                    | 页面、路由、受众、主要状态和操作入口                                                        |
| [UI_STYLE_GUIDE.md](UI_STYLE_GUIDE.md)                                  | 用户指定的明暗卡片参考图、指标/变更摘要规范、P0-08实施顺序与真实页面验收要求                |
| [USE_CASES.md](USE_CASES.md)                                            | 后端业务用例、输入、结果、审计和失败处理                                                    |
| [AGENT_RPC.md](AGENT_RPC.md)                                            | 宿主机 Agent 的 gRPC/Unix Socket 契约和安全边界                                             |
| [PERMISSIONS.md](PERMISSIONS.md)                                        | Authentik 管理员组、普通用户、字段可见性和操作矩阵                                          |
| [DATA_MODEL.md](DATA_MODEL.md)                                          | PostgreSQL/Valkey 数据模型、关系、索引和保留策略                                            |
| [ROADMAP.md](ROADMAP.md)                                                | 分阶段开发任务、依赖、验收条件和测试要求                                                    |
| [统一供应商与AI驱动Live2D](AI_PROVIDERS_LIVE2D.md)                      | 供应商配置、酒馆调用和 Live2D 动作设计；已有部分配置功能，实际模型与 Live2D 待验收          |
| [C#酒馆与AI看板娘设计](AI_TAVERN_MASCOT.md)                             | 当前明确纳入范围的架构、页面/权限/数据、dsh-pet六类能力、依赖、失败恢复与分批验收           |
| [酒馆逐项移植验收账本](AI_TAVERN_ACCEPTANCE.md)                         | 272 个 ST 条目和 6 个 PET 类别的实现进展、测试和剩余工作                                    |
| [dsh-pet固定源码调研](research/DSH_PET_REFERENCE.md)                    | 动画/物理/碎碎念/对话/余额/睡眠事实、源文件blob与Vue/C#迁移及素材许可边界                   |
| [AI 看板娘早期桥接调研](research/AI_MASCOT_SILLYTAVERN_CODEX_DOCKER.md) | 历史酒馆/Subscriptions/Codex CLI/Docker路线；现以C#重构为准，保留CLI首批待验证适配方向      |
| [酒馆完整功能清单](research/SILLYTAVERN_FEATURE_INVENTORY.md)           | 已纳入范围的22域206能力、14随包模块归属与66目录扩展；不代表已移植/已兼容                    |

## 标识约定

| 前缀     | 含义           | 示例                   |
| -------- | -------------- | ---------------------- |
| `PAGE-*` | 页面或全屏状态 | `PAGE-CON-001`         |
| `UC-*`   | 后端用例       | `UC-CON-003`           |
| `RPC-*`  | Agent RPC      | `RPC-DKR-007`          |
| `PERM-*` | 权限动作       | `PERM-CONTAINER-START` |
| `DM-*`   | 数据实体       | `DM-JOB`               |
| `DEV-*`  | 开发任务       | `DEV-M2-014`           |

旧 `DONE/DEMO/MVP/P1/P2/HOLD` 保留为历史标记。新版统一使用“已验证/部分实现/待实现/待验收/外部启用待条件”，以 P0–P5 任务为实施顺序。未实现能力不得伪造可用路由或按钮；解除预留后仍须完成契约/权限/校验，不能直接放宽旧安全边界。

## 变更规则

1. 产品范围变化先修改 `FEATURES.md` 和“已确认决策”。
2. 页面变化同步 `PAGES.md`；业务行为同步 `USE_CASES.md`。
3. 涉及宿主机或 Docker 的行为必须同步 `AGENT_RPC.md` 和 `PERMISSIONS.md`。
4. 需要持久化时同步 `DATA_MODEL.md` 并创建 EF Core migration。
5. 最后把实现顺序和验收条件同步到 `ROADMAP.md`。
6. 不在文档中记录密码、Token、产品密钥、私钥或真实 Secret 值。
