using AgentForge.Domain;

namespace AgentForge.Orchestrator.Workflow;

public enum WorkflowEvent
{
    HumanApproved,      // aprova o plano (Backlog) ou a entrega (AwaitingApproval)
    HumanRejected,
    Started,            // dependências em Done
    DevDone,
    ReviewerApproved,   // revisões em sequência
    SecurityApproved,
    ReviewsApproved,    // revisões em paralelo: as duas aprovaram
    ChangesRequested,
    QaPassed,
    QaFailed,
    ReworkLimitReached,
    AgentFailed,
    Retry,
    Skip,
    Cancel,
}

/// <summary>
/// Tabela de transições válidas do WorkItem. Para acrescentar uma etapa, basta incluir linhas aqui
/// (e o passo correspondente no WorkItemProcessor).
/// </summary>
public static class WorkflowDefinition
{
    /// <summary>No terceiro retorno ao Dev a tarefa vai para Blocked.</summary>
    public const int MaxRework = 3;

    private static readonly Dictionary<(WorkItemState, WorkflowEvent), WorkItemState> Table = Build();

    private static Dictionary<(WorkItemState, WorkflowEvent), WorkItemState> Build()
    {
        var t = new Dictionary<(WorkItemState, WorkflowEvent), WorkItemState>
        {
            [(WorkItemState.Backlog, WorkflowEvent.HumanApproved)] = WorkItemState.Todo,
            [(WorkItemState.Todo, WorkflowEvent.Started)] = WorkItemState.InDevelopment,
            [(WorkItemState.Todo, WorkflowEvent.AgentFailed)] = WorkItemState.Blocked,

            [(WorkItemState.InDevelopment, WorkflowEvent.DevDone)] = WorkItemState.ReviewerReview,
            [(WorkItemState.InDevelopment, WorkflowEvent.AgentFailed)] = WorkItemState.Blocked,

            [(WorkItemState.ReviewerReview, WorkflowEvent.ReviewerApproved)] = WorkItemState.SecurityReview,
            [(WorkItemState.ReviewerReview, WorkflowEvent.ReviewsApproved)] = WorkItemState.Qa,
            [(WorkItemState.ReviewerReview, WorkflowEvent.ChangesRequested)] = WorkItemState.InDevelopment,
            [(WorkItemState.ReviewerReview, WorkflowEvent.ReworkLimitReached)] = WorkItemState.Blocked,
            [(WorkItemState.ReviewerReview, WorkflowEvent.AgentFailed)] = WorkItemState.Blocked,

            [(WorkItemState.SecurityReview, WorkflowEvent.SecurityApproved)] = WorkItemState.Qa,
            [(WorkItemState.SecurityReview, WorkflowEvent.ChangesRequested)] = WorkItemState.InDevelopment,
            [(WorkItemState.SecurityReview, WorkflowEvent.ReworkLimitReached)] = WorkItemState.Blocked,
            [(WorkItemState.SecurityReview, WorkflowEvent.AgentFailed)] = WorkItemState.Blocked,

            [(WorkItemState.Qa, WorkflowEvent.QaPassed)] = WorkItemState.AwaitingApproval,
            [(WorkItemState.Qa, WorkflowEvent.QaFailed)] = WorkItemState.InDevelopment,
            [(WorkItemState.Qa, WorkflowEvent.ReworkLimitReached)] = WorkItemState.Blocked,
            [(WorkItemState.Qa, WorkflowEvent.AgentFailed)] = WorkItemState.Blocked,

            [(WorkItemState.AwaitingApproval, WorkflowEvent.HumanApproved)] = WorkItemState.Done,
            [(WorkItemState.AwaitingApproval, WorkflowEvent.HumanRejected)] = WorkItemState.InDevelopment,

            [(WorkItemState.Blocked, WorkflowEvent.Retry)] = WorkItemState.InDevelopment, // fallback; o destino real vem de RetryTarget

            [(WorkItemState.InDevelopment, WorkflowEvent.Skip)] = WorkItemState.ReviewerReview,
            [(WorkItemState.ReviewerReview, WorkflowEvent.Skip)] = WorkItemState.SecurityReview,
            [(WorkItemState.SecurityReview, WorkflowEvent.Skip)] = WorkItemState.Qa,
            [(WorkItemState.Qa, WorkflowEvent.Skip)] = WorkItemState.AwaitingApproval,
        };

        foreach (var state in Enum.GetValues<WorkItemState>().Where(s => !IsTerminal(s)))
            t[(state, WorkflowEvent.Cancel)] = WorkItemState.Cancelled;
        return t;
    }

    public static WorkItemState? Next(WorkItemState state, WorkflowEvent evt) =>
        Table.TryGetValue((state, evt), out var next) ? next : null;

    public static bool IsTerminal(WorkItemState s) => s is WorkItemState.Done or WorkItemState.Cancelled;

    /// <summary>
    /// Determina o destino de um Retry: retoma do estado salvo em BlockedFromState (se for um estado retomável),
    /// ou cai no fallback InDevelopment.
    /// </summary>
    public static WorkItemState RetryTarget(WorkItemState? blockedFromState) =>
        blockedFromState is WorkItemState.InDevelopment or WorkItemState.ReviewerReview
            or WorkItemState.SecurityReview or WorkItemState.Qa or WorkItemState.Todo
            ? blockedFromState.Value
            : WorkItemState.InDevelopment;

    /// <summary>Estados que o orquestrador precisa retomar depois de um restart.</summary>
    public static readonly WorkItemState[] Resumable =
    [
        WorkItemState.Backlog, WorkItemState.Todo, WorkItemState.InDevelopment, WorkItemState.ReviewerReview,
        WorkItemState.SecurityReview, WorkItemState.Qa, WorkItemState.AwaitingApproval,
    ];
}
