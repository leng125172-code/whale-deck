using System.Text.Json;
using WhaleDeck.Application.Models;
using WhaleDeck.Application.Sites;
using WhaleDeck.Domain.Entities;

namespace WhaleDeck.Infrastructure.Persistence;

public sealed partial class WebsiteAcmeOrders
{
    private WebsiteAcmeOrder ReadOrder(WebsiteAcmeOrderRecord row) =>
        JsonSerializer.Deserialize<WebsiteAcmeOrder>(Unseal(Scope(row), "order", row.ProtectedOrder ?? throw Invalid()))
            ?? throw Invalid();

    public async Task<WebsiteAcmeStatus> ReviewAsync(TerminalActor actor, WebsiteAcmeRequest request,
        Func<CancellationToken, Task> authorize, CancellationToken token)
    {
        await authorize(token);
        var owner = actor.Subject;
        var spec = request.Normalize();
        var row = await Find(owner, spec.Id, token) ?? throw new KeyNotFoundException("WEBSITE_ACME_NOT_FOUND");
        Match(row, Digest(spec));
        if (row.State != "ReceiptPending") throw Conflict();
        var receipt = ReadOrder(row);
        using var account = OpenKey(AccountProtector(owner), await Account(owner, token) ?? throw Invalid());
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromMinutes(1));
        await client.CheckReceiptAsync(receipt, account, spec.Domains, authorize, deadline.Token);
        return await AcceptReceiptAsync(actor, spec, receipt, authorize, deadline.Token);
    }

    private Task<WebsiteAcmeStatus> AcceptReceiptAsync(TerminalActor actor, WebsiteAcmeRequest spec,
        WebsiteAcmeOrder receipt, Func<CancellationToken, Task> authorize, CancellationToken token) =>
        Locked(actor.Subject, async ct =>
        {
            var row = await Current(actor.Subject, spec.Id, Digest(spec), ct);
            if (row.State is not ("ReceiptPending" or "Ordered") || ReadOrder(row) != receipt) throw Conflict();
            if (row.State == "ReceiptPending")
            {
                row.State = "Ordered";
                row.UpdatedAtUtc = clock.GetUtcNow();
                Audit(actor, spec.Id, "ordered");
            }
            return Status(row);
        }, authorize, token);

    public Task<WebsiteAcmeStatus> CloseAsync(TerminalActor actor, Guid id, Guid certificateId, string expectedState,
        Func<CancellationToken, Task> authorize, CancellationToken token) =>
        Locked(actor.Subject, async ct =>
        {
            var row = await Find(actor.Subject, id, ct) ?? throw new KeyNotFoundException("WEBSITE_ACME_NOT_FOUND");
            if (row.CertificateId != certificateId || expectedState is not ("Submitting" or "ReceiptPending")) throw Conflict();
            if (row.State == "Closed") return Status(row);
            var now = clock.GetUtcNow();
            if (row.State != expectedState || now < row.UpdatedAtUtc + WebsiteAcmeOrderView.CloseDelay) throw Conflict();
            db.Attach(row);
            row.State = "Closed";
            row.ProtectedKey = null;
            row.ProtectedOrder = null;
            row.UpdatedAtUtc = now;
            Audit(actor, id, "closed");
            return Status(row);
        }, authorize, token);
}
