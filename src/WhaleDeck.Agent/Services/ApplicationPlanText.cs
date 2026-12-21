namespace WhaleDeck.Agent.Services;

/// <summary>Display text only; action identifiers and plan bindings remain unchanged.</summary>
public static class ApplicationPlanText
{
    public static string Action(string action) => action switch
    {
        "install" => "安装",
        "start" => "启动",
        "stop" => "停止",
        "restart" => "重启",
        "update" => "更新",
        "reinstall" => "重装",
        "uninstall" => "卸载",
        "pull" => "拉取镜像",
        "redeploy" => "重部署",
        "configure" => "修改配置",
        "backup" => "备份",
        "rehearse-restore" => "试恢复备份",
        "verify-backup" => "校验备份",
        "cleanup-backups" => "清理备份",
        _ => action
    };
}
