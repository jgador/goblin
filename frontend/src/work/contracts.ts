import type {
    WorkStatus,
    AttemptStatus,
    AttentionReason,
    FailureKind,
    WorkEventKind,
    GitRepositoryAuthorizationStatus,
    GitAuthorizationSource,
    WorkAction,
    GitRepositoryOperationState,
} from "../api/values.js";
// Goblin-owned Work HTTP views. IDs remain decimal strings.
// Property names follow the existing JSON contract, just as C# uses JsonPropertyName.
export type GitRepositoryGrant = {
    login: string;
    branch: string;
    baseBranch: string;
    allowPush: boolean;
    allowPullRequest: boolean;
    authorizationSource?: GitAuthorizationSource;
};
export type GitRepositoryChange = {
    repository: string;
    gitAuthorName?: string;
    gitAuthorEmail?: string;
    grant?: GitRepositoryGrant;
};
export type ExecutionTarget = {
    runtime: string;
    requestedModel?: string;
    requestedEffort?: string;
    repository?: GitRepositoryChange;
};
export type WorkGitRepositoryRequest = {
    repositories: string[];
    target: ExecutionTarget;
};
export type GitRepositoryAuthorization = {
    id: string;
    status: GitRepositoryAuthorizationStatus;
    target: ExecutionTarget;
    enableRepository: boolean;
    retry: boolean;
};
export type Attempt = {
    id: string;
    status: AttemptStatus;
    agentId?: string;
    queuedAt?: string;
    claimedAt?: string;
    startedAt?: string;
    finishedAt?: string;
    target: ExecutionTarget;
    session?: { model?: string };
    failure?: FailureKind;
    environmentReference?: string;
    cleanupPending?: boolean;
    cleanupFailed?: boolean;
    turnNumber?: number;
    workspaceNumber?: number;
    checkpointId?: string;
    releaseWorkspace?: boolean;
    priorTurns?: {
        number: number;
        workspaceNumber: number;
        startedAt?: string;
        finishedAt?: string;
        session?: { model?: string };
        checkpointId?: string;
    }[];
};
export type Work = {
    id: string;
    title?: string | null;
    description: string;
    status: WorkStatus;
    agentId?: string;
    attention?: { reason: AttentionReason; failure?: FailureKind };
    workspace?: { repository: string };
    repositoryRequest?: WorkGitRepositoryRequest;
    repositoryAuthorization?: GitRepositoryAuthorization;
    repositoryCandidates?: string[];
    gitEffects?: {
        attemptId: string;
        operation: "publish" | "pull-request";
        state: GitRepositoryOperationState;
        commit?: string;
        url?: string;
        checkpointId?: string;
    }[];
    attempts: Attempt[];
    history: {
        sequence: string;
        kind: WorkEventKind;
        text?: string;
        failure?: FailureKind;
        occurredAt: string;
        attemptId?: string;
        decisionId?: string;
    }[];
    decisions: {
        id: string;
        attemptId?: string;
        question: string;
        answer?: string;
        requestedAt?: string;
        answeredAt?: string;
    }[];
    results: {
        attemptId: string;
        text: string;
        proposedAt?: string;
        approvedAt?: string;
        requestedChanges?: string;
    }[];
    artifacts: {
        name: string;
        reference: string;
        attemptId?: string;
        createdAt?: string;
    }[];
};
export type WorkspaceCheckpoint = {
    id: string;
    attemptId: string;
    turnNumber: number;
    repository: string;
    branch: string;
    commitSha: string;
    createdAt: string;
};
export type View = {
    version: string;
    createdAt: string;
    updatedAt: string;
    work: Work;
    projectId?: string | null;
};
export type Conversation = {
    id: string;
    title: string;
    workId?: string;
    messages: {
        id: string;
        text: string;
        createdAt: string;
        source?: {
            provider: string;
            userId: string;
            workspaceId: string;
            channelId: string;
            threadId: string;
            messageId: string;
        };
    }[];
};

export type ModelSelectionPayload = {
    modelSelectionProvided?: true;
    model?: string | null;
    reasoningEffort?: string | null;
};
export type SelectedWorkAction =
    | ({
          action: typeof WorkAction.Execute | typeof WorkAction.Retry;
      } & ModelSelectionPayload)
    | ({
          action: typeof WorkAction.FollowUp;
          text: string;
          attemptId: string;
      } & ModelSelectionPayload)
    | ({
          action: typeof WorkAction.RunInProject;
          projectId: string;
      } & ModelSelectionPayload)
    | { action: typeof WorkAction.Reconcile | typeof WorkAction.Cancel }
    | {
          action:
              | typeof WorkAction.PublishCheckpoint
              | typeof WorkAction.ReconcilePublication;
          attemptId: string;
          checkpointId: string;
          openDraftPullRequest?: true;
      }
    | { action: typeof WorkAction.Approve; attemptId?: string }
    | {
          action:
              | typeof WorkAction.RequestChanges
              | typeof WorkAction.Answer
              | typeof WorkAction.Rename
              | typeof WorkAction.AddContext;
          text: string;
          attemptId?: string;
          decisionId?: string;
      };
export type WorkCommandPayload = { commandId: string; workId: string } & (
    | { action: typeof WorkAction.Create; text: string }
    | {
          action: typeof WorkAction.CreateAndRun;
          text: string;
          projectId: string;
      }
    | ({ expectedVersion: string } & SelectedWorkAction)
);
export type ConversationCommandPayload = {
    conversationId: string;
    messageId: string;
} & ({ text: string } | { text: null; workId: string; projectId?: string });
