using AgentForge.Domain;
using AgentForge.Execution;
using AgentForge.Infrastructure.Persistence;
using AgentForge.Orchestrator.Workflow;
using Microsoft.EntityFrameworkCore;

namespace AgentForge.Api.GitHub;

/// <summary>
/// Publica sozinho o branch da tarefa assim que ela chega a Done (aprovada por uma pessoa, ou direto no modo automático). Só empurra
/// o branch da tarefa (nunca a base), pelo origin do clone (a mesma chave SSH do pull) ou, em projetos HTTPS, com o token do GitHub; com erro, registra o motivo na tarefa
/// (<c>PushError</c>) e o botão "Abrir PR" continua podendo tentar de novo. Não abre o PR: isso segue sendo uma ação humana.
/// </summary>
public sealed class AutoBranchPublisher(AppDbContext db, PullRequestService pullRequests, ILogger<AutoBranchPublisher> logger) : IBranchPublisher
{
    public async Task PublishAsync(Guid workItemId, CancellationToken ct)
    {
        var item = await db.WorkItems.FirstOrDefaultAsync(w => w.Id == workItemId, ct);
        if (item is null || item.State != WorkItemState.Done || item.PushedAt is not null) return;

        var projectId = item.ProjectId ?? db.Demands.Where(d => d.Id == item.DemandId).Select(d => d.ProjectId).First();
        var project = await db.Projects.FirstAsync(p => p.Id == projectId, ct);
        try
        {
            await pullRequests.PushBranchAsync(item, project, ct);
        }
        catch (PullRequestException ex)
        {
            logger.LogWarning("Publicação automática do branch da tarefa {Task} falhou", workItemId);
            var msg = Secrets.MaskUrls(ex.Message);
            item.PushError = msg.Length > 480 ? msg[..480] : msg;
            await db.SaveChangesAsync(CancellationToken.None);
        }
    }

    public async Task PublishDemandAsync(Guid demandId, CancellationToken ct)
    {
        var demand = await db.Demands.FirstOrDefaultAsync(d => d.Id == demandId, ct);
        if (demand is null || demand.Status != DemandStatus.Done || demand.PushedAt is not null) return;

        var projectIds = demand.ProjectId is { } pid
            ? new List<Guid> { pid }
            : await db.WorkItems.Where(w => w.DemandId == demandId && w.ProjectId != null)
                .Select(w => w.ProjectId!.Value).Distinct().ToListAsync(ct);
        var errors = new List<string>();
        foreach (var projId in projectIds)
        {
            var project = await db.Projects.FirstAsync(p => p.Id == projId, ct);
            try
            {
                await pullRequests.PushDemandBranchAsync(demand, project, ct);
            }
            catch (PullRequestException ex)
            {
                logger.LogWarning("Publicação automática do branch da demanda {Demand} no projeto {Project} falhou", demandId, project.Name);
                errors.Add($"{project.Name}: {Secrets.MaskUrls(ex.Message)}");
            }
        }
        if (errors.Count > 0)
        {
            var msg = string.Join("; ", errors);
            demand.PushError = msg.Length > 480 ? msg[..480] : msg;
            await db.SaveChangesAsync(CancellationToken.None);
        }
    }

    public async Task PublishDemandIncrementalAsync(Guid demandId, Guid projectId, CancellationToken ct)
    {
        var demand = await db.Demands.FirstOrDefaultAsync(d => d.Id == demandId, ct);
        if (demand is null) return;
        var project = await db.Projects.FirstOrDefaultAsync(p => p.Id == projectId, ct);
        if (project is null) return;
        try
        {
            await pullRequests.PushDemandBranchAsync(demand, project, ct);
            logger.LogInformation("Push incremental do branch da demanda {Demand} no projeto {Project}", demandId, project.Name);
        }
        catch (PullRequestException ex)
        {
            logger.LogWarning("Push incremental do branch da demanda {Demand} no projeto {Project} falhou: {Error}", demandId, project.Name, Secrets.MaskUrls(ex.Message));
        }
    }
}
