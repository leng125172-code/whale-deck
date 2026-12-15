using Grpc.Core;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using WhaleDeck.Application.Development;
using WhaleDeck.Application.Models;
using WhaleDeck.Application.Sites;

namespace WhaleDeck.Api.Middleware;

public static class TraceAndErrors
{
    public static async Task WriteProblemAsync(HttpContext context)
    {
        var exception = context.Features.Get<IExceptionHandlerFeature>()?.Error;
        var (status, code, title) = exception switch
        {
            ArgumentException { Message: "AI_PROVIDER_INVALID" } =>
                (StatusCodes.Status400BadRequest, "AI_PROVIDER_INVALID", "Use valid provider references, bounded connection settings and explicit credential input."),
            ArgumentException { Message: "AI_PROVIDER_LIMIT" } =>
                (StatusCodes.Status413PayloadTooLarge, "AI_PROVIDER_LIMIT", "The provider configuration exceeds its byte or item budget."),
            InvalidOperationException { Message: "AI_PROVIDER_CHANGED" or "AI_PROVIDER_REMOVAL_CONFIRMATION_REQUIRED" or "AI_PROVIDER_IN_USE" or "AI_PROVIDER_CREDENTIAL_REBIND_REQUIRED" } =>
                (StatusCodes.Status409Conflict, exception.Message, "Reload current providers, review references and confirm removals. Clear credentials explicitly before changing their destination."),
            InvalidOperationException { Message: "AI_PROVIDER_CREDENTIAL_UNAVAILABLE" } =>
                (StatusCodes.Status503ServiceUnavailable, "AI_PROVIDER_CREDENTIAL_UNAVAILABLE", "Credential protection is unavailable. Existing saved credentials have been retained."),
            ArgumentException { Message: "TAVERN_TEMPLATE_INVALID" or "TAVERN_INSTRUCT_INVALID" or "TAVERN_STORY_INVALID" } =>
                (StatusCodes.Status400BadRequest, "TAVERN_TEMPLATE_INVALID", "Use valid private templates, names and preset references."),
            ArgumentException { Message: "TAVERN_TEMPLATE_LIMIT" or "TAVERN_INSTRUCT_LIMIT" or "TAVERN_STORY_LIMIT" } =>
                (StatusCodes.Status413PayloadTooLarge, "TAVERN_TEMPLATE_LIMIT", "The template configuration exceeds its byte or processing budget."),
            InvalidOperationException { Message: "TAVERN_TEMPLATE_CHANGED" } =>
                (StatusCodes.Status409Conflict, "TAVERN_TEMPLATE_CHANGED", "Reload the current saved templates before saving."),
            ArgumentException { Message: "TAVERN_AUTHOR_NOTE_INVALID" } =>
                (StatusCodes.Status400BadRequest, "TAVERN_AUTHOR_NOTE_INVALID", "Use bounded author note text, roles, positions and frequencies."),
            ArgumentException { Message: "TAVERN_AUTHOR_NOTE_LIMIT" } =>
                (StatusCodes.Status413PayloadTooLarge, "TAVERN_AUTHOR_NOTE_LIMIT", "The author note or retained archive exceeds its bounded byte budget."),
            InvalidOperationException { Message: "TAVERN_AUTHOR_NOTE_CHANGED" } =>
                (StatusCodes.Status409Conflict, "TAVERN_AUTHOR_NOTE_CHANGED", "Reload the current default author note before saving."),
            InvalidOperationException { Message: "TAVERN_CHARACTER_AUTHOR_NOTE_CHANGED" } =>
                (StatusCodes.Status409Conflict, "TAVERN_CHARACTER_AUTHOR_NOTE_CHANGED", "Reload the current character author note before saving."),
            InvalidOperationException { Message: "TAVERN_AUTHOR_NOTE_BUDGET" } =>
                (StatusCodes.Status409Conflict, "TAVERN_AUTHOR_NOTE_BUDGET", "Clear unused character author notes before saving more."),
            InvalidOperationException { Message: "TAVERN_AUTHOR_NOTE_BUSY" } =>
                (StatusCodes.Status429TooManyRequests, "TAVERN_AUTHOR_NOTE_BUSY", "Wait for the current author note operation before retrying."),
            ArgumentException { Message: "TAVERN_TIME_INVALID" } =>
                (StatusCodes.Status400BadRequest, "TAVERN_TIME_INVALID", "Use a supported time zone and bounded locale name."),
            ArgumentException { Message: "TAVERN_TIME_LIMIT" } =>
                (StatusCodes.Status413PayloadTooLarge, "TAVERN_TIME_LIMIT", "The time operation exceeds its bounded processing budget."),
            ArgumentException { Message: "TAVERN_REGEX_INVALID" or "TAVERN_REGEX_CAPTURE_INVALID" } =>
                (StatusCodes.Status400BadRequest, "TAVERN_REGEX_INVALID", "Use valid bounded regex rules and capture references."),
            ArgumentException { Message: "TAVERN_REGEX_LIMIT" } =>
                (StatusCodes.Status413PayloadTooLarge, "TAVERN_REGEX_LIMIT", "The regex operation exceeds its bounded processing budget."),
            InvalidOperationException { Message: "TAVERN_REGEX_CHANGED" } =>
                (StatusCodes.Status409Conflict, "TAVERN_REGEX_CHANGED", "Reload both saved rule scopes before changing them."),
            InvalidOperationException { Message: "TAVERN_REGEX_BUDGET" } =>
                (StatusCodes.Status409Conflict, "TAVERN_REGEX_BUDGET", "The private regex configuration storage budget has been reached."),
            InvalidOperationException { Message: "TAVERN_REGEX_BUSY" } =>
                (StatusCodes.Status429TooManyRequests, "TAVERN_REGEX_BUSY", "Wait for the current rule operation before retrying."),
            InvalidOperationException { Message: "TAVERN_REGEX_REQUIRES_MACROS" } =>
                (StatusCodes.Status422UnprocessableEntity, "TAVERN_REGEX_REQUIRES_MACROS", "The replacement requires an unavailable macro."),
            TimeoutException { Message: "TAVERN_REGEX_TIMEOUT" } =>
                (StatusCodes.Status422UnprocessableEntity, "TAVERN_REGEX_TIMEOUT", "The regex expression exceeded its time budget."),
            ArgumentException { Message: "TAVERN_WORLD_FILTER_INVALID" or "TAVERN_WORLD_FILTER_REFERENCE_INVALID" } =>
                (StatusCodes.Status400BadRequest, "TAVERN_WORLD_FILTER_INVALID", "Select bounded references from your current character and tag catalog."),
            ArgumentException { Message: "TAVERN_WORLD_FILTER_LIMIT" } =>
                (StatusCodes.Status413PayloadTooLarge, "TAVERN_WORLD_FILTER_LIMIT", "The private world book filter reference budget has been reached."),
            InvalidOperationException { Message: "TAVERN_WORLD_FILTER_CHANGED" } =>
                (StatusCodes.Status409Conflict, "TAVERN_WORLD_FILTER_CHANGED", "Reload the current tag and character references before saving."),
            ArgumentException { Message: "TAVERN_WORLD_SCAN_INVALID" } =>
                (StatusCodes.Status400BadRequest, "TAVERN_WORLD_SCAN_INVALID", "Use valid saved scan settings and bounded inspection parameters."),
            InvalidOperationException { Message: "TAVERN_WORLD_SCAN_CHANGED" } =>
                (StatusCodes.Status409Conflict, "TAVERN_WORLD_SCAN_CHANGED", "Reload the saved world book scan settings before saving."),
            InvalidOperationException { Message: "TAVERN_WORLD_SCAN_BUSY" } =>
                (StatusCodes.Status429TooManyRequests, "TAVERN_WORLD_SCAN_BUSY", "Wait for the current keyword scan before retrying."),
            ArgumentException { Message: "TAVERN_MACRO_LIMIT" } =>
                (StatusCodes.Status413PayloadTooLarge, "TAVERN_MACRO_LIMIT", "The identity macro expansion exceeds its bounded work budget."),
            ArgumentException { Message: "TAVERN_MACRO_SEED_INVALID" } =>
                (StatusCodes.Status400BadRequest, "TAVERN_MACRO_SEED_INVALID", "The imported choice seed cannot be read. The original archive remains available for export."),
            ArgumentException { Message: "TAVERN_WORLD_SCAN_LIMIT" } =>
                (StatusCodes.Status413PayloadTooLarge, "TAVERN_WORLD_SCAN_LIMIT", "The keyword scan exceeds its bounded work budget."),
            ArgumentException { Message: "TAVERN_WORLDBOOK_BINDING_INVALID" } =>
                (StatusCodes.Status400BadRequest, "TAVERN_WORLDBOOK_BINDING_INVALID", "Use a valid scope, target and ordered distinct world book selection."),
            InvalidOperationException { Message: "TAVERN_WORLDBOOK_BINDING_CHANGED" } =>
                (StatusCodes.Status409Conflict, "TAVERN_WORLDBOOK_BINDING_CHANGED", "Reload the binding and its target before saving."),
            ArgumentException { Message: "TAVERN_WORLDBOOK_INVALID" or "TAVERN_WORLDBOOK_LIMIT" } =>
                (StatusCodes.Status400BadRequest, "TAVERN_WORLDBOOK_INVALID", "Use a bounded world book with valid, distinct entries and fields."),
            InvalidOperationException { Message: "TAVERN_WORLDBOOK_CHANGED" or "TAVERN_WORLDBOOK_ID_USED" } =>
                (StatusCodes.Status409Conflict, "TAVERN_WORLDBOOK_CHANGED", "Reload the world book before saving or choose a new identifier."),
            InvalidOperationException { Message: "TAVERN_WORLDBOOK_BUDGET" } =>
                (StatusCodes.Status409Conflict, "TAVERN_WORLDBOOK_BUDGET", "The private world book storage limit has been reached."),
            RpcException { StatusCode: StatusCode.InvalidArgument } => (StatusCodes.Status400BadRequest, "AGENT_INVALID_ARGUMENT", "The Agent request is invalid."),
            RpcException { StatusCode: StatusCode.NotFound } => (StatusCodes.Status404NotFound, "AGENT_RESOURCE_NOT_FOUND", "The Agent resource was not found."),
            RpcException { StatusCode: StatusCode.PermissionDenied } => (StatusCodes.Status403Forbidden, "AGENT_OPERATION_FORBIDDEN", "The Agent operation is not permitted."),
            RpcException { StatusCode: StatusCode.FailedPrecondition } => (StatusCodes.Status409Conflict, "AGENT_PRECONDITION_FAILED", "The Agent operation prerequisites are not satisfied."),
            RpcException { StatusCode: StatusCode.Aborted } => (StatusCodes.Status409Conflict, "AGENT_VERSION_CONFLICT", "The resource changed since planning."),
            RpcException { StatusCode: StatusCode.ResourceExhausted } => (StatusCodes.Status429TooManyRequests, "AGENT_RESOURCE_BUDGET", "The Agent resource budget is exhausted. Try again later."),
            RpcException { StatusCode: StatusCode.Unavailable or StatusCode.DeadlineExceeded } => (StatusCodes.Status503ServiceUnavailable, "AGENT_UNAVAILABLE", "The Agent is temporarily unavailable."),
            RpcException { StatusCode: StatusCode.Unimplemented } => (StatusCodes.Status503ServiceUnavailable, "AGENT_CAPABILITY_UNSUPPORTED", "The Agent does not support this capability."),
            WorkspaceSourceException { Failure: WorkspaceSourceFailure.Missing } => (StatusCodes.Status404NotFound, "WORKSPACE_SOURCE_PREVIOUS_NOT_FOUND", "The retained source is unavailable."),
            WorkspaceSourceException { Failure: WorkspaceSourceFailure.Conflict } => (StatusCodes.Status409Conflict, "WORKSPACE_SOURCE_PREVIOUS_CHANGED", "The retained source no longer matches the publication."),
            WorkspaceSourceException { Failure: WorkspaceSourceFailure.Rejected } => (StatusCodes.Status422UnprocessableEntity, "WORKSPACE_SOURCE_PREVIOUS_REJECTED", "The retained source cannot be exported."),
            WorkspaceSourceException { Failure: WorkspaceSourceFailure.Integrity } => (StatusCodes.Status502BadGateway, "WORKSPACE_SOURCE_PREVIOUS_INCOMPLETE", "The retained source export could not be verified."),
            WorkspaceSourceException => (StatusCodes.Status503ServiceUnavailable, "WORKSPACE_SOURCE_PREVIOUS_UNAVAILABLE", "The retained source export is temporarily unavailable."),
            WorkspaceLifecycleException { Failure: WorkspaceLifecycleFailure.Integrity } =>
                (StatusCodes.Status502BadGateway, "WORKSPACE_LIFECYCLE_UNVERIFIED", "The workspace host receipt could not be verified."),
            WorkspaceArchiveException { Failure: WorkspaceArchiveFailure.Integrity } =>
                (StatusCodes.Status502BadGateway, "WORKSPACE_ARCHIVE_UNVERIFIED", "The archive host receipt could not be verified."),
            WorkspaceArchiveException =>
                (StatusCodes.Status503ServiceUnavailable, "WORKSPACE_ARCHIVE_AGENT_REQUIRED", "The archive Agent is unavailable; the original task remains retained."),
            InvalidOperationException { Message: "WORKSPACE_ARCHIVE_NOT_SETTLED" } =>
                (StatusCodes.Status409Conflict, "WORKSPACE_ARCHIVE_NOT_SETTLED", "Cancel or complete the archive and obtain host confirmation before resuming."),
            PostgresException { SqlState: PostgresErrorCodes.CheckViolation, ConstraintName: "ck_workspace_archive_not_settled" } or
            DbUpdateException { InnerException: PostgresException { SqlState: PostgresErrorCodes.CheckViolation, ConstraintName: "ck_workspace_archive_not_settled" } } =>
                (StatusCodes.Status409Conflict, "WORKSPACE_ARCHIVE_NOT_SETTLED", "Cancel or complete the archive and obtain host confirmation before resuming."),
            WorkspaceLifecycleException { Failure: WorkspaceLifecycleFailure.Rejected } =>
                (StatusCodes.Status409Conflict, "WORKSPACE_LIFECYCLE_HOST_CHANGED", "The workspace host state changed. Prepare a fresh plan."),
            WorkspaceLifecycleException =>
                (StatusCodes.Status503ServiceUnavailable, "WORKSPACE_LIFECYCLE_AGENT_REQUIRED", "The workspace lifecycle Agent is unavailable."),
            InvalidOperationException { Message: "WORKSPACE_LIFECYCLE_NOT_IDLE" } =>
                (StatusCodes.Status409Conflict, "WORKSPACE_LIFECYCLE_NOT_IDLE", "Finish or cancel active tasks and source imports before stopping the workspace."),
            InvalidOperationException { Message: "WORKSPACE_LIFECYCLE_GIT_DRAINING" } =>
                (StatusCodes.Status409Conflict, "WORKSPACE_LIFECYCLE_GIT_DRAINING", "A recently canceled Git acquisition is still within its host teardown window."),
            InvalidOperationException { Message: "WORKSPACE_LIFECYCLE_INACTIVE" } =>
                (StatusCodes.Status409Conflict, "WORKSPACE_LIFECYCLE_INACTIVE", "Resume the workspace before submitting new work."),
            InvalidOperationException { Message: "WORKSPACE_TEMPLATE_CHANGED" } =>
                (StatusCodes.Status409Conflict, "WORKSPACE_TEMPLATE_CHANGED", "Refresh the catalog and confirm the current workspace template."),
            ArgumentException { Message: "WORKSPACE_PIPELINE_GRAPH_INVALID" } =>
                (StatusCodes.Status400BadRequest, "WORKSPACE_PIPELINE_GRAPH_INVALID", "The pipeline steps or dependencies are invalid."),
            InvalidOperationException { Message: "TAVERN_PERSONA_MACRO_CHOICE_REQUIRED" } =>
                (StatusCodes.Status409Conflict, "TAVERN_PERSONA_MACRO_CHOICE_REQUIRED", "Choose whether to swap character and user macros before conversion."),
            ArgumentException { Message: "TAVERN_PERSONA_BACKUP_INVALID" } =>
                (StatusCodes.Status400BadRequest, "TAVERN_PERSONA_BACKUP_INVALID", "Use a supported Persona configuration backup within its size limits."),
            ArgumentException { Message: "TAVERN_CARD_LINK_INVALID" or "TAVERN_CARD_LINK_SOURCE_NOT_APPROVED" } =>
                (StatusCodes.Status400BadRequest, "TAVERN_CARD_LINK_NOT_APPROVED", "Enter an approved HTTPS character card link."),
            ArgumentException { Message: "TAVERN_CHARACTER_PNG_INVALID" } =>
                (StatusCodes.Status400BadRequest, "TAVERN_CHARACTER_PNG_INVALID", "The PNG or APNG image is invalid or exceeds its limits."),
            ArgumentException { Message: "TAVERN_CHARACTER_TAGS_INVALID" } =>
                (StatusCodes.Status400BadRequest, "TAVERN_CHARACTER_TAGS_INVALID", "Use 64 or fewer distinct, nonempty tags."),
            ArgumentException { Message: "TAVERN_CHARACTER_TOKENIZER_INVALID" } =>
                (StatusCodes.Status400BadRequest, "TAVERN_CHARACTER_TOKENIZER_INVALID", "Choose a supported role card tokenizer."),
            ArgumentException { Message: "TAVERN_CHAT_TITLE_INVALID" } =>
                (StatusCodes.Status400BadRequest, "TAVERN_CHAT_TITLE_INVALID", "Enter a chat title of at most 120 characters."),
            ArgumentException { Message: "TAVERN_CHAT_TEXT_INVALID" } =>
                (StatusCodes.Status400BadRequest, "TAVERN_CHAT_TEXT_INVALID", "Enter valid message text of at most 16,000 characters."),
            ArgumentException { Message: "TAVERN_CHAT_EXPORT_TOO_LARGE" } =>
                (StatusCodes.Status413PayloadTooLarge, "TAVERN_CHAT_EXPORT_TOO_LARGE", "The text transcript exceeds the 16 MiB export limit."),
            ArgumentException { Message: "TAVERN_CHAT_ARCHIVE_INVALID" } =>
                (StatusCodes.Status400BadRequest, "TAVERN_CHAT_ARCHIVE_INVALID", "Choose a valid JSONL chat archive."),
            ArgumentException { Message: "TAVERN_CHAT_ARCHIVE_LIMIT" } =>
                (StatusCodes.Status413PayloadTooLarge, "TAVERN_CHAT_ARCHIVE_LIMIT", "The chat archive exceeds 16 MiB or 10,000 messages."),
            InvalidOperationException { Message: "TAVERN_CHAT_VERSION_CHANGED" } =>
                (StatusCodes.Status409Conflict, "TAVERN_CHAT_VERSION_CHANGED", "Reload this chat to continue with the current message history."),
            InvalidOperationException { Message: "TAVERN_CHAT_ID_USED" } =>
                (StatusCodes.Status409Conflict, "TAVERN_CHAT_ID_USED", "This chat or message ID has already been used."),
            ArgumentException { Message: "TAVERN_CHARACTER_FILTER_TAGS_CONFLICT" } =>
                (StatusCodes.Status400BadRequest, "TAVERN_CHARACTER_FILTER_TAGS_CONFLICT", "A tag cannot be both included and excluded."),
            ArgumentException { Message: "TAVERN_CHARACTER_BATCH_TAGS_CONFLICT" } =>
                (StatusCodes.Status400BadRequest, "TAVERN_CHARACTER_BATCH_TAGS_CONFLICT", "Use distinct tags for additions and removals."),
            ArgumentException { Message: "TAVERN_CHARACTER_BATCH_OPERATION_INVALID" } =>
                (StatusCodes.Status400BadRequest, "TAVERN_CHARACTER_BATCH_OPERATION_INVALID", "Choose one supported batch tag operation."),
            ArgumentException { Message: "TAVERN_CHARACTER_PREVIEW_TAGS_INVALID" } =>
                (StatusCodes.Status400BadRequest, "TAVERN_CHARACTER_PREVIEW_TAGS_INVALID", "Choose tags from this character card preview."),
            KeyNotFoundException { Message: "TAVERN_CARD_PREVIEW_NOT_FOUND" } =>
                (StatusCodes.Status404NotFound, "TAVERN_CARD_PREVIEW_NOT_FOUND", "The character card preview is unavailable or has expired."),
            InvalidOperationException { Message: "TAVERN_CARD_PREVIEW_CAPACITY" } =>
                (StatusCodes.Status503ServiceUnavailable, "TAVERN_CARD_PREVIEW_CAPACITY", "The preview storage is busy. Retry shortly."),
            ArgumentException { Message: "TAVERN_CHARACTER_SELECTION_INVALID" } =>
                (StatusCodes.Status400BadRequest, "TAVERN_CHARACTER_SELECTION_INVALID", "Choose a change and 1–100 distinct current characters."),
            ArgumentException { Message: "TAVERN_LIBRARY_LAYOUT_INVALID" } =>
                (StatusCodes.Status400BadRequest, "TAVERN_LIBRARY_LAYOUT_INVALID", "Use distinct tag names, valid folder states, and six-digit hexadecimal colors."),
            ArgumentException { Message: "TAVERN_PERSONA_INVALID" } =>
                (StatusCodes.Status400BadRequest, "TAVERN_PERSONA_INVALID", "Use bounded personas with distinct IDs and valid selections, roles and positions."),
            ArgumentException { Message: "TAVERN_PERSONA_AVATAR_INVALID" } =>
                (StatusCodes.Status400BadRequest, "TAVERN_PERSONA_AVATAR_INVALID", "Choose a valid PNG image and current persona version."),
            ArgumentException { Message: "TAVERN_PERSONA_AVATAR_LIMIT" } =>
                (StatusCodes.Status413PayloadTooLarge, "TAVERN_PERSONA_AVATAR_LIMIT", "The persona image exceeds 8 MiB."),
            InvalidOperationException { Message: "TAVERN_PERSONA_CHANGED" } =>
                (StatusCodes.Status409Conflict, "TAVERN_PERSONA_CHANGED", "Reload the persona settings before changing this identity."),
            InvalidOperationException { Message: "TAVERN_PERSONA_CHOICE_REQUIRED" } =>
                (StatusCodes.Status409Conflict, "TAVERN_PERSONA_CHOICE_REQUIRED", "Choose a connected persona for this chat."),
            KeyNotFoundException { Message: "TAVERN_PERSONA_NOT_FOUND" } =>
                (StatusCodes.Status404NotFound, "TAVERN_PERSONA_NOT_FOUND", "This persona is unavailable."),
            ArgumentException { Message: "TAVERN_PROMPT_INVALID" } =>
                (StatusCodes.Status400BadRequest, "TAVERN_PROMPT_INVALID", "Use bounded prompt text and distinct modules with valid roles, depths and triggers."),
            ArgumentException { Message: "TAVERN_PROMPT_LIMIT" } =>
                (StatusCodes.Status413PayloadTooLarge, "TAVERN_PROMPT_LIMIT", "The saved prompt configuration exceeds its storage budget."),
            InvalidOperationException { Message: "TAVERN_PROMPT_CHANGED" } =>
                (StatusCodes.Status409Conflict, "TAVERN_PROMPT_CHANGED", "Reload the prompt settings and review the current version before saving."),
            ArgumentException { Message: "TAVERN_LIBRARY_BACKUP_INVALID" } =>
                (StatusCodes.Status400BadRequest, "TAVERN_LIBRARY_BACKUP_INVALID", "Choose a valid version 1 character library backup."),
            ArgumentException { Message: "TAVERN_LIBRARY_BACKUP_LIMIT" } =>
                (StatusCodes.Status413PayloadTooLarge, "TAVERN_LIBRARY_BACKUP_LIMIT", "This library exceeds the backup size limit."),
            InvalidOperationException { Message: "TAVERN_LIBRARY_LAYOUT_CHANGED" } =>
                (StatusCodes.Status409Conflict, "TAVERN_LIBRARY_LAYOUT_CHANGED", "Reload the library layout and review the changes."),
            KeyNotFoundException { Message: "TAVERN_LIBRARY_FOLDER_NOT_FOUND" } =>
                (StatusCodes.Status404NotFound, "TAVERN_LIBRARY_FOLDER_NOT_FOUND", "The character folder is unavailable."),
            ArgumentException { Message: "TAVERN_CHARACTER_CARD_METADATA_TOO_LARGE" } =>
                (StatusCodes.Status400BadRequest, "TAVERN_CHARACTER_CARD_METADATA_TOO_LARGE", "The retained character card metadata exceeds its size limit."),
            ArgumentException { Message: "TAVERN_CARD_EXPORT_REQUIRES_CHARX" } =>
                (StatusCodes.Status422UnprocessableEntity, "TAVERN_CARD_EXPORT_REQUIRES_CHARX", "Download the CHARX archive to retain the embedded files."),
            InvalidOperationException { Message: "TAVERN_CARD_LINK_UNAVAILABLE" } =>
                (StatusCodes.Status502BadGateway, "TAVERN_CARD_LINK_UNAVAILABLE", "The approved card source could not be reached."),
            InvalidOperationException { Message: "TAVERN_CARD_LINK_RATE_LIMITED" } =>
                (StatusCodes.Status429TooManyRequests, "TAVERN_CARD_LINK_RATE_LIMITED", "The card source is limiting requests. Try again later."),
            InvalidOperationException { Message: "WORKSPACE_PIPELINE_ALREADY_PENDING" } =>
                (StatusCodes.Status409Conflict, "WORKSPACE_PIPELINE_ALREADY_PENDING", "A pipeline for this workspace is already pending."),
            InvalidOperationException { Message: "WORKSPACE_RUN_AGENT_POSTGRES_REQUIRED" } =>
                (StatusCodes.Status503ServiceUnavailable, "WORKSPACE_RUN_AGENT_POSTGRES_REQUIRED", "The workspace Agent does not support the registered PostgreSQL dependency."),
            InvalidOperationException { Message: "WORKSPACE_PIPELINE_PARALLEL_UNAVAILABLE" } =>
                (StatusCodes.Status503ServiceUnavailable, "WORKSPACE_PIPELINE_PARALLEL_UNAVAILABLE", "The workspace Agent does not support isolated parallel steps."),
            InvalidOperationException { Message: "WORKSPACE_PIPELINE_KEY_CONFLICT" } =>
                (StatusCodes.Status409Conflict, "WORKSPACE_PIPELINE_KEY_CONFLICT", "The submission key is already bound to another request."),
            BadHttpRequestException { StatusCode: StatusCodes.Status413PayloadTooLarge } =>
                (StatusCodes.Status413PayloadTooLarge, "REQUEST_TOO_LARGE", "The request exceeds its size limit."),
            WebsiteCertificateException error =>
                (StatusCodes.Status422UnprocessableEntity, error.Code, "无法读取证书，请检查证书、私钥和用途。"),
            ArgumentException { Message: "WEBSITE_CERTIFICATE_INPUT_INVALID" } =>
                (StatusCodes.Status400BadRequest, "WEBSITE_CERTIFICATE_INPUT_INVALID", "证书请求无效，请检查名称、版本和输入大小。"),
            InvalidOperationException { Message: "WEBSITE_CERTIFICATE_PUBLIC_MATERIAL_INVALID" or "WEBSITE_CERTIFICATE_CHECK_REQUIRES_CURRENT_READ" } =>
                (StatusCodes.Status503ServiceUnavailable, "WEBSITE_CERTIFICATE_INSPECTION_UNAVAILABLE", "暂时无法检查公开证书，请重新查询证书后再试。"),
            InvalidOperationException { Message: "WEBSITE_CERTIFICATE_REVOKED" } =>
                (StatusCodes.Status409Conflict, "WEBSITE_CERTIFICATE_REVOKED", "证书或其签发链已撤销，请更换证书后重新发布。"),
            InvalidOperationException { Message: "WEBSITE_CERTIFICATE_CHANGED" or "WEBSITE_CERTIFICATE_IDEMPOTENCY_CONFLICT" } =>
                (StatusCodes.Status409Conflict, "WEBSITE_CERTIFICATE_CHANGED", "证书或操作记录已变化，请刷新后核对。"),
            InvalidOperationException { Message: "WEBSITE_CERTIFICATE_BUDGET" } =>
                (StatusCodes.Status409Conflict, "WEBSITE_CERTIFICATE_BUDGET", "证书或操作记录已达到当前存储上限。"),
            InvalidOperationException { Message: "WEBSITE_CERTIFICATE_KEY_UNAVAILABLE" or "WEBSITE_CERTIFICATE_STORAGE_INVALID" } =>
                (StatusCodes.Status503ServiceUnavailable, "WEBSITE_CERTIFICATE_KEY_UNAVAILABLE", "证书密钥暂不可用，请检查服务端密钥存储。"),
            InvalidOperationException { Message: "WEBSITE_PUBLICATION_CHANGED" } =>
                (StatusCodes.Status409Conflict, "WEBSITE_PUBLICATION_CHANGED", "网站已变更，请刷新详情后重试。"),
            ArgumentException { Message: "WEBSITE_HTTPS_REDIRECT_INVALID" } =>
                (StatusCodes.Status400BadRequest, "WEBSITE_HTTPS_REDIRECT_INVALID", "请保留 HTTP 地址，并选择本站域名和已绑定证书的 HTTPS 端口。"),
            InvalidOperationException { Message: "WEBSITE_HTTPS_REDIRECT_REQUIRED" } =>
                (StatusCodes.Status409Conflict, "WEBSITE_HTTPS_REDIRECT_REQUIRED", "本站已开启 HTTPS 跳转。请重新打开草稿，确认是否保留跳转。"),
            InvalidOperationException { Message: "WEBSITE_HTTPS_REDIRECT_UNAVAILABLE" } =>
                (StatusCodes.Status409Conflict, "WEBSITE_HTTPS_REDIRECT_UNAVAILABLE", "当前 Agent 不支持 HTTPS 跳转，请先升级。"),
            ArgumentException { Message: "WEBSITE_TRANSFER_LIMITS_INVALID" } =>
                (StatusCodes.Status400BadRequest, "WEBSITE_TRANSFER_LIMITS_INVALID", "请检查并发请求数和下载速度。"),
            InvalidOperationException { Message: "WEBSITE_TRANSFER_LIMITS_REQUIRED" } =>
                (StatusCodes.Status409Conflict, "WEBSITE_TRANSFER_LIMITS_REQUIRED", "网站已设限。请重新打开草稿，保留原值或填 0 取消限制。"),
            InvalidOperationException { Message: "WEBSITE_TRANSFER_LIMITS_UNAVAILABLE" } =>
                (StatusCodes.Status409Conflict, "WEBSITE_TRANSFER_LIMITS_UNAVAILABLE", "当前 Agent 不支持网站限速，请先升级。"),
            InvalidOperationException { Message: "WEBSITE_HOMEPAGE_INDETERMINATE" } =>
                (StatusCodes.Status503ServiceUnavailable, "WEBSITE_HOMEPAGE_INDETERMINATE", "没有收到有效的首页检查结果。"),
            InvalidOperationException { Message: "WEBSITE_CENTER_DISABLED" } =>
                (StatusCodes.Status503ServiceUnavailable, "WEBSITE_CENTER_DISABLED", "Website hosting is not enabled on this host."),
            UnauthorizedAccessException => (StatusCodes.Status403Forbidden, "AUTH_FORBIDDEN", "The operation is not permitted."),
            NotificationSnapshotUnavailableException => (StatusCodes.Status404NotFound, "NOTIFICATION_READ_SNAPSHOT_UNAVAILABLE", "The notification read snapshot is unavailable. Prepare a new snapshot."),
            KeyNotFoundException => (StatusCodes.Status404NotFound, "RESOURCE_NOT_FOUND", "The requested resource was not found."),
            DbUpdateConcurrencyException => (StatusCodes.Status409Conflict, "CONCURRENCY_CONFLICT", "The resource was changed by another request."),
            ArgumentException { Message: "TAVERN_CONTEXT_LIMIT" } =>
                (StatusCodes.Status413PayloadTooLarge, "TAVERN_CONTEXT_LIMIT", "The saved context exceeds the inspection limit."),
            ArgumentException { Message: "TAVERN_PROMPT_OVERRIDE_LIMIT" } =>
                (StatusCodes.Status413PayloadTooLarge, "TAVERN_PROMPT_OVERRIDE_LIMIT", "The expanded role prompt exceeds 128 KiB."),
            ArgumentException { Message: "TAVERN_CONTEXT_INVALID" } =>
                (StatusCodes.Status400BadRequest, "TAVERN_CONTEXT_INVALID", "Review the context inspection options."),
            ArgumentException => (StatusCodes.Status400BadRequest, "VALIDATION_FAILED", "The request is invalid."),
            InvalidOperationException => (StatusCodes.Status409Conflict, "OPERATION_CONFLICT", "The operation cannot be completed in the current state."),
            _ => (StatusCodes.Status500InternalServerError, "INTERNAL_ERROR", "An internal error occurred.")
        };
        context.Response.StatusCode = status;
        await context.Response.WriteAsJsonAsync(new ProblemDetails
        {
            Status = status,
            Title = title,
            Extensions = { ["code"] = code, ["traceId"] = context.TraceIdentifier }
        });
    }
}
