using System.Text.RegularExpressions;

namespace WhaleDeck.Application.Security;

public static class ImagePullReference
{
    private const string Component = @"[a-z0-9]+(?:(?:[.]|_{1,2}|-+)[a-z0-9]+)*";
    private static readonly Regex Reference = new(
        @"\A" + Component + "(?:/" + Component + @")*(?::[A-Za-z0-9_][A-Za-z0-9_.-]{0,127})?(?:@sha256:[a-f0-9]{64})?\z",
        RegexOptions.NonBacktracking);

    public static bool IsValid(string? image)
    {
        if (image is not { Length: > 0 and <= 255 } || image.Contains("..", StringComparison.Ordinal) ||
            !Reference.IsMatch(image)) return false;
        return IsRegistryApproved(image);
    }

    public static bool IsRegistryApproved(string image)
    {
        var slash = image.IndexOf('/');
        if (slash < 0) return true;
        var first = image[..slash];
        if (!first.Contains('.') && !first.Contains(':') && first != "localhost") return true;
        return first is "docker.io" or "ghcr.io" or "quay.io" or "xuanyuan.cloud" or
            "docker.xuanyuan.run" or "registry.cn-hangzhou.aliyuncs.com";
    }
}
