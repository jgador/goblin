using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Goblin.Contracts.Conversations;
using Goblin.Contracts.Runtime;
using Goblin.Persistence;
using Microsoft.EntityFrameworkCore;
using ExternalMessage = Goblin.Persistence.Entities.ExternalMessage;

namespace Goblin.Application.Work;

public sealed partial class ExternalConversationStore
{
    public async Task<ExternalSteeringUpdate[]> PendingSteeringUpdatesAsync(ExternalInstallation installation, CancellationToken token)
    {
        await using GoblinDbContext db = await _factory.CreateDbContextAsync(token);
        var messages = await UnnotifiedSteering(db, installation).OrderBy(message => message.Id)
            .Select(message => new { message.Id, message.WorkId, message.ChannelId, message.ThreadId, message.MessageId, message.SteeringState })
            .ToArrayAsync(token);
        return [.. messages.Select(message => new ExternalSteeringUpdate(message.Id, message.WorkId!.Value, message.ChannelId,
            message.ThreadId, message.MessageId, Enum.Parse<ExecutionSteeringOutcome>(message.SteeringState!)))];
    }

    public async Task<bool> SteeringUpdateIsCurrentAsync(ExternalInstallation installation, ExternalSteeringUpdate update, CancellationToken token)
    {
        await using GoblinDbContext db = await _factory.CreateDbContextAsync(token);
        return await MatchingUpdate(db, installation, update).AnyAsync(token);
    }

    public async Task SteeringUpdateSentAsync(ExternalInstallation installation, ExternalSteeringUpdate update, CancellationToken token)
    {
        await using GoblinDbContext db = await _factory.CreateDbContextAsync(token);
        await MatchingUpdate(db, installation, update)
            .ExecuteUpdateAsync(setters => setters.SetProperty(message => message.SteeringNotifiedAt, DateTime.UtcNow), token);
    }

    private static IQueryable<ExternalMessage> UnnotifiedSteering(GoblinDbContext db, ExternalInstallation installation) =>
        ExternalSteeringStore.AuthorizedMessages(db).Where(message => message.InstallationId == installation.Id &&
            message.WorkspaceId == installation.WorkspaceId && message.WorkId != null &&
            (message.SteeringState == nameof(ExternalSteeringState.Delivered) || message.SteeringState == nameof(ExternalSteeringState.Unavailable) ||
             message.SteeringState == nameof(ExternalSteeringState.Uncertain)) &&
            message.SteeringNotifiedAt == null);

    private static IQueryable<ExternalMessage> MatchingUpdate(GoblinDbContext db, ExternalInstallation installation, ExternalSteeringUpdate update) =>
        UnnotifiedSteering(db, installation).Where(message => message.Id == update.Id && message.WorkId == update.WorkId &&
            message.ChannelId == update.ChannelId && message.ThreadId == update.ThreadId && message.MessageId == update.MessageId &&
            message.SteeringState == update.Outcome.ToString());
}
