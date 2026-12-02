using System.Linq;
using System.Threading.Tasks;
using Goblin.Application.Work;
using Goblin.Contracts.Conversations;
using Goblin.Contracts.Runtime;
using Goblin.Core.Work;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Goblin.Application.Tests;

public sealed partial class DurabilityTests
{
    [DatabaseFact]
    public async Task SlackFollowUpsAreFencedToOneTurnAndStatusReadsDoNotDispatchOrAnswer()
    {
        await using Fixture fixture = await Fixture.CreateAsync();
        var installation = new ExternalInstallation("steering-installation", "T123", "A123", "U123");
        ExternalMessage Message(string id, string text, string user = "U456") => new()
        {
            Installation = installation,
            EventId = "event-" + id,
            UserId = user,
            ChannelId = "D123",
            ThreadId = "20.000001",
            MessageId = id,
            Text = text,
            Direct = true
        };
        long workId;
        ExecutionSteeringTurn turn;
        ExecutionSteeringMessage claimed;
        using (IServiceScope scope = fixture.Host.Services.CreateScope())
        {
            ExternalConversationStore conversations = scope.ServiceProvider.GetRequiredService<ExternalConversationStore>();
            ExternalSteeringStore steering = scope.ServiceProvider.GetRequiredService<ExternalSteeringStore>();
            ExternalLinkCode link = await conversations.StartLinkAsync(installation, "owner-session", default);
            await conversations.AcceptAsync(Message("19.000001", "link " + link.Code), default);
            await conversations.ProcessNextAsync(installation, default);
            await conversations.ConfirmLinkAsync(installation, "owner-session", link.Id, default);
            await conversations.AcceptAsync(Message("20.000001", "Explain the build schedule"), default);
            workId = (await conversations.ProcessNextAsync(installation, default))!.WorkId!.Value;
            WorkView starting = await fixture.Until(workId, view => view.Work.Attempts[^1].Status == AttemptStatus.Starting);
            long attemptId = starting.Work.Attempts[^1].Id;
            turn = new(workId, attemptId, 1, "runtime-session", "runtime-turn");

            ExternalMessage correction = Message("20.000002", "Focus on the nightly schedule.");
            await Task.WhenAll(conversations.AcceptAsync(correction, default), conversations.AcceptAsync(correction, default));
            Assert.Equal(ExternalReplyKind.FollowUpPending, (await conversations.ProcessNextAsync(installation, default))!.Kind);
            Assert.Null(await conversations.ProcessNextAsync(installation, default));
            Assert.Null(await steering.ClaimAsync(turn, default));

            fixture.Runtime.Observations[attemptId] = new(ObservationKind.Running, new("test-model", "runtime-session", "runtime-turn"), "Reading the schedule");
            await fixture.Reconcile(workId, attemptId);
            await conversations.AcceptAsync(Message("20.000003", "What's the status of this?"), default);
            ExternalReply status = (await conversations.ProcessNextAsync(installation, default))!;
            Assert.Equal(ExternalReplyKind.WorkStatus, status.Kind);
            Assert.Contains("Running", status.Notice);
            Assert.Matches(@"Latest agent-reported progress \(\d{4}-\d{2}-\d{2} \d{2}:\d{2}:\d{2} UTC\)", status.Notice);
            Assert.Contains("Reading the schedule", status.Notice);
            WorkMessage saved = Assert.Single((await fixture.Get(workId)).Work.Messages);
            Assert.Null(await steering.ClaimAsync(turn with { TurnNumber = 2 }, default));
            Assert.Null(await steering.ClaimAsync(turn with { OperationReference = "other-turn" }, default));
            await conversations.AcceptAsync(Message("20.000004", "status?", "U999"), default);
            Assert.Equal(ExternalReplyKind.AccessRequired, (await conversations.ProcessNextAsync(installation, default))!.Kind);
            claimed = Assert.Single((await Task.WhenAll(steering.ClaimAsync(turn, default), steering.ClaimAsync(turn, default))).OfType<ExecutionSteeringMessage>());
            Assert.Equal(saved.Id, claimed.ContextId);
            Assert.Equal(correction.Text, claimed.Text);
        }

        await fixture.RestartAsync();
        using IServiceScope restarted = fixture.Host.Services.CreateScope();
        ExternalSteeringStore recovered = restarted.ServiceProvider.GetRequiredService<ExternalSteeringStore>();
        ExternalConversationStore slack = restarted.ServiceProvider.GetRequiredService<ExternalConversationStore>();
        Assert.Null(await recovered.ClaimAsync(turn, default));
        await recovered.RecordAsync(new(turn with { SessionReference = "other-session" }, claimed.Id, ExecutionSteeringOutcome.Delivered), default);
        Assert.Empty(await slack.PendingSteeringUpdatesAsync(installation, default));
        await recovered.RecordAsync(new(turn, claimed.Id, ExecutionSteeringOutcome.Delivered), default);
        ExternalSteeringUpdate delivered = Assert.Single(await slack.PendingSteeringUpdatesAsync(installation, default));
        Assert.Equal(ExecutionSteeringOutcome.Delivered, delivered.Outcome);
        Assert.Equal("20.000002", delivered.MessageId);
        Assert.Equal("20.000001", delivered.ThreadId);
        Assert.True(await slack.SteeringUpdateIsCurrentAsync(installation, delivered, default));
        await slack.SteeringUpdateSentAsync(installation, delivered, default);
        Assert.False(await slack.SteeringUpdateIsCurrentAsync(installation, delivered, default));

        await slack.AcceptAsync(Message("20.000005", "Include a summary."), default);
        await slack.AcceptAsync(Message("20.000006", "Use the current schedule."), default);
        Assert.Equal(ExternalReplyKind.FollowUpPending, (await slack.ProcessNextAsync(installation, default))!.Kind);
        Assert.Equal(ExternalReplyKind.FollowUpPending, (await slack.ProcessNextAsync(installation, default))!.Kind);
        Assert.NotNull(await recovered.ClaimAsync(turn, default)); // No runtime receipt before the turn stops.
        await slack.AcceptAsync(Message("20.000007", "This arrived before the question."), default);
        fixture.Runtime.Observations[turn.AttemptId] = new(ObservationKind.Paused, Text: "Which environment?");
        await fixture.Reconcile(workId, turn.AttemptId);
        Assert.Equal(ExternalReplyKind.ContextSaved, (await slack.ProcessNextAsync(installation, default))!.Kind);
        await slack.AcceptAsync(Message("20.000008", "Any updates?"), default);
        Assert.Contains("Waiting for an answer", (await slack.ProcessNextAsync(installation, default))!.Notice);
        Assert.Null(await recovered.ClaimAsync(turn, default));
        Assert.Collection(await slack.PendingSteeringUpdatesAsync(installation, default),
            update => Assert.Equal(ExecutionSteeringOutcome.Uncertain, update.Outcome),
            update => Assert.Equal(ExecutionSteeringOutcome.Unavailable, update.Outcome));
        WorkSnapshot waiting = (await fixture.Get(workId)).Work;
        Assert.Null(Assert.Single(waiting.Decisions).Answer);
        Assert.Equal(4, waiting.Messages.Length);
        Assert.Single(waiting.Attempts);
        Assert.Equal(1, fixture.Runtime.Starts[turn.AttemptId]);
    }
}
