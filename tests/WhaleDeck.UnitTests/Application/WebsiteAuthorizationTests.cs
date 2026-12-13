using WhaleDeck.Application.Abstractions;
using WhaleDeck.Application.Models;
using WhaleDeck.Application.Services;
using WhaleDeck.Application.Sites;
using WhaleDeck.Infrastructure.Identity;

namespace WhaleDeck.UnitTests.Application;

public sealed class WebsiteAuthorizationTests
{
    [Fact]
    public async Task UsesCurrentDirectoryAndActualBffRegistryInsteadOfClaimedGroups()
    {
        var sessions = new MemoryBffSessionStorage(TimeProvider.System);
        var actor = Actor();
        Assert.True(await sessions.CreateAsync(actor.LoginBinding, actor.Subject, new byte[] { 1 }, DateTimeOffset.UtcNow.AddHours(1), default));
        var directory = new Directory { Current = Current(actor.Subject, true) };
        await new WebsiteAuthorization(directory, sessions, TimeProvider.System).RequireAdministratorAsync(actor, default);
        Assert.Equal(1, directory.Calls);
        directory.Current = Current(actor.Subject, false);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => new WebsiteAuthorization(directory, sessions, TimeProvider.System)
            .RequireAdministratorAsync(actor with { Groups = ["forged-administrator"] }, default));
    }

    [Theory]
    [InlineData("expired")]
    [InlineData("wrong-subject")]
    [InlineData("logout")]
    [InlineData("wrong-binding-case")]
    [InlineData("wrong-session-subject")]
    public async Task CurrentIdentityAndExactActiveLoginAreBothRequired(string mode)
    {
        var actor = Actor();
        var sessions = new MemoryBffSessionStorage(TimeProvider.System);
        Assert.True(await sessions.CreateAsync(actor.LoginBinding, mode == "wrong-session-subject" ? "peer" : actor.Subject,
            new byte[] { 1 }, DateTimeOffset.UtcNow.AddHours(1), default));
        var directory = new Directory { Current = Current(mode == "wrong-subject" ? "peer" : actor.Subject, true) };
        if (mode == "expired") directory.Current = directory.Current with { PermissionExpiresAtUtc = DateTimeOffset.UtcNow.AddSeconds(-1) };
        if (mode == "logout") await sessions.RemoveAsync(actor.LoginBinding, null, default);
        if (mode == "wrong-binding-case") actor = actor with { LoginBinding = actor.LoginBinding.ToLowerInvariant() };
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => new WebsiteAuthorization(directory, sessions, TimeProvider.System)
            .RequireAdministratorAsync(actor, default));
    }

    [Fact]
    public async Task LogoutDuringDirectoryLookupIsRejectedAfterTheLookup()
    {
        var actor = Actor();
        var sessions = new MemoryBffSessionStorage(TimeProvider.System);
        Assert.True(await sessions.CreateAsync(actor.LoginBinding, actor.Subject, new byte[] { 1 }, DateTimeOffset.UtcNow.AddHours(1), default));
        var directory = new Directory { Current = Current(actor.Subject, true), DuringLookup = () => sessions.RemoveAsync(actor.LoginBinding, null, default) };
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => new WebsiteAuthorization(directory, sessions, TimeProvider.System)
            .RequireAdministratorAsync(actor, default));
    }

    [Fact]
    public async Task CancellationAndDirectoryFailureNeverProduceAuthorization()
    {
        var actor = Actor();
        var sessions = new MemoryBffSessionStorage(TimeProvider.System);
        Assert.True(await sessions.CreateAsync(actor.LoginBinding, actor.Subject, new byte[] { 1 }, DateTimeOffset.UtcNow.AddHours(1), default));
        var directory = new Directory { Current = Current(actor.Subject, true), DuringLookup = () => throw new InvalidOperationException("directory-unavailable") };
        var authorization = new WebsiteAuthorization(directory, sessions, TimeProvider.System);
        await Assert.ThrowsAsync<InvalidOperationException>(() => authorization.RequireAdministratorAsync(actor, default));
        using var canceled = new CancellationTokenSource(); canceled.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => authorization.RequireAdministratorAsync(actor, canceled.Token));
    }

    private static TerminalActor Actor() => new("owner", null, [], BffSessionValidation.Binding(new string('c', 64)), "website-auth", null);
    private static CurrentUserDto Current(string subject, bool administrator) => new(subject, null, [], administrator, DateTimeOffset.UtcNow.AddHours(1));
    private sealed class Directory : IPrivilegedIdentityDirectory
    {
        public required CurrentUserDto Current { get; set; }
        public Func<Task>? DuringLookup { get; init; }
        public int Calls { get; private set; }
        public async Task<CurrentUserDto> ResolveForPrivilegedActionAsync(string subject, string? name, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested(); Calls++;
            if (DuringLookup is not null) await DuringLookup();
            return Current;
        }
    }
}
