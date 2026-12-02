using Goblin.Application.Connections;
using Goblin.Application.GitRepositories;
using Goblin.Application.Runtime;
using Goblin.Application.Work;
using Goblin.Application.Workspaces;
using JasperFx;
using Microsoft.Extensions.DependencyInjection;
using Wolverine;
using Wolverine.EntityFrameworkCore;
using Wolverine.ErrorHandling;
using Wolverine.Postgresql;

namespace Goblin.Application;

public static class ApplicationServices
{
    public static void ConfigureMessaging(WolverineOptions options, string connection, bool inspectionEnabled = false)
    {
        options.PersistMessagesWithPostgresql(connection, "public").OverrideAutoCreateResources(AutoCreate.None);
        options.AutoBuildMessageStorageOnStartup = AutoCreate.None;
        options.UseEntityFrameworkCoreTransactions();
        options.Discovery.DisableConventionalDiscovery();
        options.Discovery.IncludeType(typeof(DispatchWorkHandler));
        options.Discovery.IncludeType(typeof(ReconcileWorkHandler));
        options.Discovery.IncludeType(typeof(ExecuteGitRepositoryOperationHandler));
        options.Discovery.IncludeType(typeof(WorkspaceCheckpointPublisherHandler));
        options.Discovery.IncludeType(typeof(ReconcileWorkPatchesHandler));
        options.Discovery.IncludeType(typeof(DeleteClosedWorkspaceHandler));
        if (inspectionEnabled) options.Discovery.IncludeType(typeof(InspectionHandler));
        options.LocalQueue("work").UseDurableInbox();
        options.PublishMessage<DispatchWork>().ToLocalQueue("work");
        options.PublishMessage<ReconcileWork>().ToLocalQueue("work");
        options.PublishMessage<ExecuteGitRepositoryOperation>().ToLocalQueue("work");
        options.PublishMessage<PublishWorkspaceCheckpoint>().ToLocalQueue("work");
        options.PublishMessage<ReconcileWorkspacePublication>().ToLocalQueue("work");
        options.PublishMessage<ReconcileWorkPatches>().ToLocalQueue("work");
        options.PublishMessage<DeleteClosedWorkspace>().ToLocalQueue("work");
        options.PublishMessage<StartInspection>().ToLocalQueue("work");
        options.PublishMessage<StopInspection>().ToLocalQueue("work");
        options.Policies.OnException<System.Exception>().MoveToErrorQueue();
    }

    public static void AddWorkApplication(this IServiceCollection services)
    {
        services.AddSingleton<WorkOutboxFactory>();
        services.AddSingleton<IdentityStore>();
        services.AddSingleton<WorkStore>();
        services.AddSingleton<ConnectionStore>();
        services.AddSingleton<InspectionStore>();
        services.AddSingleton<GitHubStore>();
        services.AddScoped<GitRepositorySetupStore>();
        services.AddSingleton<GitRepositoryOperationStore>();
        services.AddSingleton<WorkspaceCheckpointPublisher>();
        services.AddSingleton<WorkspaceCheckpointCoordinator>();
        services.AddScoped<ConversationStore>();
        services.AddScoped<ExternalConversationStore>();
        services.AddSingleton<ExternalSteeringStore>();
        services.AddSingleton<ExecutionCoordinator>();
        services.AddHostedService<WorkRecovery>();
    }

    public static void AddModelCatalog(this IServiceCollection services)
    {
        services.AddSingleton<ModelCatalogRefreshCoordinator>();
        services.AddHostedService(services => services.GetRequiredService<ModelCatalogRefreshCoordinator>());
        services.AddSingleton<ModelCatalogStore>();
    }
}
