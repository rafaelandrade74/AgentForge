using AgentForge.Domain;
using AgentForge.Execution;
using AgentForge.Infrastructure.Persistence;
using AgentForge.Orchestrator.Agents;
using AgentForge.Orchestrator.Environments;
using AgentForge.Orchestrator.Workflow;
using AgentForge.Orchestrator.Workspaces;
using Microsoft.EntityFrameworkCore;

namespace AgentForge.Api.Endpoints;

public static class CrudEndpoints
{
    public static void MapCrudEndpoints(this IEndpointRouteBuilder app)
    {
        var api = app.MapGroup("/api").RequireAuthorization();
        MapProjectGroups(api.MapGroup("/project-groups").WithTags("ProjectGroups"));
        MapProjects(api.MapGroup("/projects").WithTags("Projects"));
        MapDemands(api.MapGroup("/demands").WithTags("Demands"));
        MapWorkItems(api.MapGroup("/work-items").WithTags("WorkItems"));
        MapAgentRuns(api.MapGroup("/agent-runs").WithTags("AgentRuns"));
        MapFindings(api.MapGroup("/review-findings").WithTags("ReviewFindings"));
        MapRoleConfigs(api.MapGroup("/role-configs").WithTags("RoleConfigs"));
        api.MapGet("/approvals", (AppDbContext db, CancellationToken ct) => ApprovalsAsync(db, ct))
            .WithTags("WorkItems").WithSummary("Tarefas aguardando a aprovação da entrega, de todos os projetos (as mais antigas primeiro).");
        api.MapGet("/pending-actions", (AppDbContext db, CancellationToken ct) => PendingActionsAsync(db, ct))
            .WithTags("WorkItems").WithSummary("Tudo que precisa de ação humana: aprovações, bloqueios, erros de push.");
    }

    internal static async Task<List<ApprovalDto>> ApprovalsAsync(AppDbContext db, CancellationToken ct) =>
        (await db.WorkItems.AsNoTracking().Where(w => w.State == WorkItemState.AwaitingApproval)
            .Join(db.Demands, w => w.DemandId, d => d.Id, (w, d) => new { Item = w, Demand = d })
            .Select(x => new
            {
                x.Item.Id, x.Item.Title,
                ProjectId = x.Item.ProjectId ?? x.Demand.ProjectId,
                DemandId = x.Demand.Id, Demand = x.Demand.Title,
                x.Item.ReworkCount, x.Item.Estimate, x.Item.BranchName, x.Item.CreatedAt,
                WaitingSince = db.AgentRuns.Where(r => r.WorkItemId == x.Item.Id).Max(r => r.FinishedAt),
            })
            .ToListAsync(ct))
        .OrderBy(a => a.WaitingSince ?? a.CreatedAt)
        .Select(a =>
        {
            var proj = a.ProjectId.HasValue ? db.Projects.AsNoTracking().FirstOrDefault(p => p.Id == a.ProjectId) : null;
            return new ApprovalDto(a.Id, a.Title, a.ProjectId, proj?.Name ?? "", a.DemandId, a.Demand, a.ReworkCount, a.Estimate, a.BranchName, a.CreatedAt, a.WaitingSince);
        })
        .ToList();

    internal static async Task<PendingActionsDto> PendingActionsAsync(AppDbContext db, CancellationToken ct)
    {
        var states = new[] { WorkItemState.AwaitingApproval, WorkItemState.Blocked };
        var items = await db.WorkItems.AsNoTracking()
            .Where(w => states.Contains(w.State) || (w.State == WorkItemState.Done && w.PushError != null))
            .Join(db.Demands, w => w.DemandId, d => d.Id, (w, d) => new { Item = w, Demand = d })
            .Select(x => new
            {
                x.Item.Id, x.Item.Title,
                ProjectId = x.Item.ProjectId ?? x.Demand.ProjectId,
                DemandId = x.Demand.Id, Demand = x.Demand.Title,
                x.Item.State, x.Item.ReworkCount, x.Item.BranchName, x.Item.CreatedAt,
                x.Item.BlockedReason, x.Item.PushError,
                WaitingSince = db.AgentRuns.Where(r => r.WorkItemId == x.Item.Id).Max(r => r.FinishedAt),
            })
            .ToListAsync(ct);

        var projectIds = items.Where(i => i.ProjectId.HasValue).Select(i => i.ProjectId!.Value).Distinct().ToList();
        var projectNames = await db.Projects.AsNoTracking().Where(p => projectIds.Contains(p.Id)).ToDictionaryAsync(p => p.Id, p => p.Name, ct);

        var list = items
            .OrderBy(a => a.WaitingSince ?? a.CreatedAt)
            .Select(a =>
            {
                var (kind, detail) = a.State switch
                {
                    WorkItemState.AwaitingApproval => ("approval", (string?)null),
                    WorkItemState.Blocked => ("blocked", a.BlockedReason),
                    _ => ("push-error", Secrets.MaskUrls(a.PushError ?? "")),
                };
                var project = a.ProjectId.HasValue && projectNames.TryGetValue(a.ProjectId.Value, out var n) ? n : "";
                return new PendingActionDto(a.Id, a.Title, a.ProjectId, project, a.DemandId, a.Demand, kind, detail, a.ReworkCount, a.BranchName, a.CreatedAt, a.WaitingSince);
            })
            .ToList();
        return new PendingActionsDto(list, list.Count);
    }

    private static IResult Invalid(string field, string message) =>
        Results.ValidationProblem(new Dictionary<string, string[]> { [field] = [message] });

    // ---------- ProjectGroups ----------
    internal static ProjectGroupDto ToDto(ProjectGroup g, int projectCount) =>
        new(g.Id, g.Name, g.Description, projectCount, g.CreatedAt);

    private static void MapProjectGroups(RouteGroupBuilder g)
    {
        g.MapGet("/", async (AppDbContext db) =>
        {
            var groups = await db.ProjectGroups.OrderBy(x => x.Name).ToListAsync();
            var counts = await db.Projects.Where(p => p.ProjectGroupId != null)
                .GroupBy(p => p.ProjectGroupId!.Value).Select(x => new { Id = x.Key, Count = x.Count() }).ToDictionaryAsync(x => x.Id, x => x.Count);
            return groups.Select(x => ToDto(x, counts.GetValueOrDefault(x.Id)));
        });
        g.MapGet("/{id:guid}", async (Guid id, AppDbContext db) =>
            await db.ProjectGroups.FindAsync(id) is { } group
                ? Results.Ok(ToDto(group, await db.Projects.CountAsync(p => p.ProjectGroupId == id)))
                : Results.NotFound());
        g.MapPost("/", async (ProjectGroupInput i, AppDbContext db) =>
        {
            if (string.IsNullOrWhiteSpace(i.Name)) return Invalid(nameof(i.Name), "Informe o nome.");
            if (await db.ProjectGroups.AnyAsync(x => x.Name == i.Name.Trim())) return Results.Conflict(new { error = "Já existe um grupo com este nome." });
            var group = new ProjectGroup { Name = i.Name.Trim(), Description = i.Description?.Trim() };
            db.ProjectGroups.Add(group);
            await db.SaveChangesAsync();
            return Results.Created($"/api/project-groups/{group.Id}", ToDto(group, 0));
        });
        g.MapPut("/{id:guid}", async (Guid id, ProjectGroupInput i, AppDbContext db) =>
        {
            if (string.IsNullOrWhiteSpace(i.Name)) return Invalid(nameof(i.Name), "Informe o nome.");
            if (await db.ProjectGroups.FindAsync(id) is not { } group) return Results.NotFound();
            if (await db.ProjectGroups.AnyAsync(x => x.Name == i.Name.Trim() && x.Id != id)) return Results.Conflict(new { error = "Já existe um grupo com este nome." });
            group.Name = i.Name.Trim();
            group.Description = i.Description?.Trim();
            await db.SaveChangesAsync();
            return Results.Ok(ToDto(group, await db.Projects.CountAsync(p => p.ProjectGroupId == id)));
        });
        g.MapDelete("/{id:guid}", async (Guid id, AppDbContext db) =>
            await db.ProjectGroups.Where(x => x.Id == id).ExecuteDeleteAsync() > 0 ? Results.NoContent() : Results.NotFound());
    }

    // ---------- Projects ----------
    internal static ProjectDto ToDto(Project p) =>
        new(p.Id, p.Name, Secrets.MaskUrls(p.RepositoryUrl), p.BaseBranch, p.BuildCommand, p.TestCommand, p.AutoMode, p.CreatedAt, p.EnvironmentId, p.StackProfileId,
            PullRequestBaseBranch: p.PullRequestBaseBranch, HasGitHubToken: p.ProtectedGitHubToken.Length > 0, ProjectGroupId: p.ProjectGroupId);

    internal static ProjectDto ToDtoWithRoles(Project p, IReadOnlyDictionary<string, Guid>? roles) =>
        ToDto(p) with { RoleEnvironments = roles is { Count: > 0 } ? new Dictionary<string, Guid>(roles) : null };

    /// <summary>Só Tech Lead e Security podem rodar em outro ambiente: Dev e QA precisam do worktree, que mora no ambiente do projeto.</summary>
    internal static readonly AgentRole[] MovableRoles = [AgentRole.TechLead, AgentRole.Security];

    private static async Task<Dictionary<Guid, Dictionary<string, Guid>>> RolesByProjectAsync(AppDbContext db) =>
        (await db.ProjectRoleEnvironments.AsNoTracking().ToListAsync())
            .GroupBy(r => r.ProjectId).ToDictionary(g => g.Key, g => g.ToDictionary(r => r.Role.ToString(), r => r.EnvironmentId));

    private static async Task<IReadOnlyDictionary<string, Guid>> RolesOfAsync(AppDbContext db, Guid projectId) =>
        (await db.ProjectRoleEnvironments.AsNoTracking().Where(r => r.ProjectId == projectId).ToListAsync())
            .ToDictionary(r => r.Role.ToString(), r => r.EnvironmentId);

    private static async Task<IResult?> ValidateRolesAsync(ProjectInput i, AppDbContext db)
    {
        foreach (var (name, environmentId) in i.RoleEnvironments ?? [])
        {
            if (!Enum.TryParse<AgentRole>(name, out var role) || !MovableRoles.Contains(role))
                return Invalid(nameof(i.RoleEnvironments), $"O papel '{name}' não pode mudar de ambiente (só TechLead e Security: Dev e QA usam o worktree do projeto).");
            if (environmentId is { } id && !await db.ExecutionEnvironments.AnyAsync(e => e.Id == id))
                return Invalid(nameof(i.RoleEnvironments), $"Ambiente do papel {name} não encontrado.");
        }
        return null;
    }

    /// <summary>null = não mexe; senão substitui (entradas sem ambiente são removidas).</summary>
    private static async Task SaveRolesAsync(AppDbContext db, Guid projectId, Dictionary<string, Guid?>? roles)
    {
        if (roles is null) return;
        db.ProjectRoleEnvironments.RemoveRange(await db.ProjectRoleEnvironments.Where(r => r.ProjectId == projectId).ToListAsync());
        foreach (var (name, environmentId) in roles)
            if (environmentId is { } id && Enum.TryParse<AgentRole>(name, out var role))
                db.ProjectRoleEnvironments.Add(new ProjectRoleEnvironment { ProjectId = projectId, Role = role, EnvironmentId = id });
        await db.SaveChangesAsync();
    }

    /// <summary>O token vai na URL de push (https://x-access-token:TOKEN@…): só caracteres de token do GitHub, nada que quebre a URL.</summary>
    private static readonly System.Text.RegularExpressions.Regex TokenPattern = new(@"^[A-Za-z0-9_\-]{20,400}$");

    private static IResult? ValidatePullRequestSettings(ProjectInput i) =>
        !string.IsNullOrWhiteSpace(i.PullRequestBaseBranch) && !AgentForge.Api.GitHub.PullRequestService.IsValidBranchName(i.PullRequestBaseBranch.Trim())
            ? Invalid(nameof(i.PullRequestBaseBranch), "Nome de branch inválido (letras, números, . _ - e /).")
        : !string.IsNullOrEmpty(i.GitHubToken) && !TokenPattern.IsMatch(i.GitHubToken.Trim())
            ? Invalid(nameof(i.GitHubToken), "Token inválido (cole só o token, sem espaços).")
        : null;

    private static void Apply(Project p, ProjectInput i, ISecretProtector protector)
    {
        if (i.PullRequestBaseBranch is not null) p.PullRequestBaseBranch = i.PullRequestBaseBranch.Trim();
        if (i.GitHubToken is not null) p.ProtectedGitHubToken = i.GitHubToken.Length == 0 ? "" : protector.Protect(i.GitHubToken.Trim());
        p.Name = i.Name.Trim();
        // a API devolve https://***@host; reenviar a URL mascarada (ex.: editar só o nome) mantém a credencial guardada
        var url = i.RepositoryUrl.Trim();
        if (!(Secrets.IsMasked(url) && url == Secrets.MaskUrls(p.RepositoryUrl))) p.RepositoryUrl = url;
        p.BaseBranch = string.IsNullOrWhiteSpace(i.BaseBranch) ? "main" : i.BaseBranch.Trim();
        p.BuildCommand = i.BuildCommand;
        p.TestCommand = i.TestCommand;
        p.AutoMode = i.AutoMode;
        p.EnvironmentId = i.EnvironmentId;
        p.StackProfileId = i.StackProfileId;
        p.ProjectGroupId = i.ProjectGroupId;
    }

    private static async Task<IResult?> ValidateEnvironmentAsync(ProjectInput i, AppDbContext db) =>
        i.EnvironmentId is { } id && !await db.ExecutionEnvironments.AnyAsync(e => e.Id == id)
            ? Invalid(nameof(i.EnvironmentId), "Ambiente não encontrado.")
            : i.StackProfileId is { } profile && !await db.StackProfiles.AnyAsync(s => s.Id == profile)
                ? Invalid(nameof(i.StackProfileId), "Perfil de stack não encontrado.")
            : i.StackProfileId is not null && i.EnvironmentId is null
                ? Invalid(nameof(i.StackProfileId), "O perfil de stack roda em container num ambiente com host agent com Docker: escolha também o ambiente.")
            : i.ProjectGroupId is { } gid && !await db.ProjectGroups.AnyAsync(g => g.Id == gid)
                ? Invalid(nameof(i.ProjectGroupId), "Grupo não encontrado.")
            : null;

    private static IResult? Validate(ProjectInput i) =>
        string.IsNullOrWhiteSpace(i.Name) ? Invalid(nameof(i.Name), "Informe o nome.")
        : string.IsNullOrWhiteSpace(i.RepositoryUrl) ? Invalid(nameof(i.RepositoryUrl), "Informe a URL do repositório.")
        : null;

    /// <summary>URL mascarada que não corresponde à guardada (ou projeto novo): não há credencial para reaproveitar.</summary>
    private static IResult? ValidateMasked(ProjectInput i, Project? existing) =>
        Secrets.IsMasked(i.RepositoryUrl) && (existing is null || i.RepositoryUrl.Trim() != Secrets.MaskUrls(existing.RepositoryUrl))
            ? Invalid(nameof(i.RepositoryUrl), "A URL contém credencial mascarada (***). Informe a URL completa.")
            : null;

    private static void MapProjects(RouteGroupBuilder g)
    {
        g.MapGet("/", async (AppDbContext db) =>
            {
                var roles = await RolesByProjectAsync(db);
                return (await db.Projects.OrderBy(p => p.Name).ToListAsync()).Select(p => ToDtoWithRoles(p, roles.GetValueOrDefault(p.Id)));
            });
        g.MapGet("/{id:guid}", async (Guid id, AppDbContext db) =>
            await db.Projects.FindAsync(id) is { } p ? Results.Ok(ToDtoWithRoles(p, await RolesOfAsync(db, id))) : Results.NotFound());
        g.MapPost("/", async (ProjectInput i, AppDbContext db, ISecretProtector protector) =>
        {
            if (Validate(i) is { } bad) return bad;
            if (ValidateMasked(i, null) is { } masked) return masked;
            if (await ValidateEnvironmentAsync(i, db) is { } badEnvironment) return badEnvironment;
            if (await ValidateRolesAsync(i, db) is { } badRoles) return badRoles;
            if (ValidatePullRequestSettings(i) is { } badPr) return badPr;
            var p = new Project();
            Apply(p, i, protector);
            db.Projects.Add(p);
            await db.SaveChangesAsync();
            await SaveRolesAsync(db, p.Id, i.RoleEnvironments);
            return Results.Created($"/api/projects/{p.Id}", ToDtoWithRoles(p, await RolesOfAsync(db, p.Id)));
        });
        g.MapPut("/{id:guid}", async (Guid id, ProjectInput i, AppDbContext db, ISecretProtector protector) =>
        {
            if (Validate(i) is { } bad) return bad;
            if (await db.Projects.FindAsync(id) is not { } p) return Results.NotFound();
            if (ValidateMasked(i, p) is { } masked) return masked;
            if (await ValidateEnvironmentAsync(i, db) is { } badEnvironment) return badEnvironment;
            if (await ValidateRolesAsync(i, db) is { } badRoles) return badRoles;
            if (ValidatePullRequestSettings(i) is { } badPr) return badPr;
            Apply(p, i, protector);
            await db.SaveChangesAsync();
            await SaveRolesAsync(db, p.Id, i.RoleEnvironments);
            return Results.Ok(ToDtoWithRoles(p, await RolesOfAsync(db, p.Id)));
        });
        g.MapDelete("/{id:guid}", async (Guid id, AppDbContext db) =>
            await db.Projects.Where(p => p.Id == id).ExecuteDeleteAsync() > 0 ? Results.NoContent() : Results.NotFound());

        g.MapPost("/{id:guid}/migrate-environment", async (Guid id, MigrateEnvironmentInput input,
            EnvironmentMigrationService migration, CancellationToken ct) =>
        {
            try
            {
                var result = await migration.MigrateAsync(id, input.TargetEnvironmentId, ct);
                return Results.Ok(new MigrationResultDto(result.BranchesPushed, result.BranchesSkipped, result.Warnings));
            }
            catch (MigrationException ex) { return Results.Conflict(new { error = ex.Message }); }
        }).WithSummary("Migra o projeto para outro ambiente, transferindo os branches ativos via origin.");
    }

    // ---------- Demands ----------
    internal static DemandDto ToDto(Demand d) => new(d.Id, d.ProjectId, d.Title, d.Description, d.Status, d.CreatedAt, d.ProjectGroupId, d.Roles,
        d.BranchName, d.PushedAt, d.PushError, d.PullRequestUrl, d.PullRequestNumber);

    private static async Task<IResult?> ValidateAsync(DemandInput i, AppDbContext db)
    {
        if (string.IsNullOrWhiteSpace(i.Title)) return Invalid(nameof(i.Title), "Informe o título.");
        if (i.ProjectId is null && i.ProjectGroupId is null)
            return Invalid(nameof(i.ProjectId), "Informe o projeto ou o grupo.");
        if (i.ProjectId is not null && i.ProjectGroupId is not null)
            return Invalid(nameof(i.ProjectId), "Informe o projeto ou o grupo, não ambos.");
        if (i.ProjectId is { } pid && !await db.Projects.AnyAsync(p => p.Id == pid))
            return Invalid(nameof(i.ProjectId), "Projeto não encontrado.");
        if (i.ProjectGroupId is { } gid && !await db.ProjectGroups.AnyAsync(g => g.Id == gid))
            return Invalid(nameof(i.ProjectGroupId), "Grupo não encontrado.");
        return null;
    }

    private static void MapDemands(RouteGroupBuilder g)
    {
        g.MapGet("/", async (Guid? projectId, Guid? projectGroupId, AppDbContext db) =>
            (await db.Demands.Where(d => (projectId == null || d.ProjectId == projectId)
                    && (projectGroupId == null || d.ProjectGroupId == projectGroupId))
                .OrderByDescending(d => d.CreatedAt).ToListAsync()).Select(ToDto));
        g.MapGet("/{id:guid}", async (Guid id, AppDbContext db) =>
            await db.Demands.FindAsync(id) is { } d ? Results.Ok(ToDto(d)) : Results.NotFound());
        g.MapPost("/", async (DemandInput i, AppDbContext db) =>
        {
            if (await ValidateAsync(i, db) is { } bad) return bad;
            var d = new Demand { ProjectId = i.ProjectId, ProjectGroupId = i.ProjectGroupId, Title = i.Title.Trim(), Description = i.Description, Status = i.Status, Roles = NormalizeRoles(i.Roles) };
            db.Demands.Add(d);
            await db.SaveChangesAsync();
            return Results.Created($"/api/demands/{d.Id}", ToDto(d));
        });
        g.MapPut("/{id:guid}", async (Guid id, DemandInput i, AppDbContext db) =>
        {
            if (await ValidateAsync(i, db) is { } bad) return bad;
            if (await db.Demands.FindAsync(id) is not { } d) return Results.NotFound();
            d.ProjectId = i.ProjectId;
            d.ProjectGroupId = i.ProjectGroupId;
            d.Title = i.Title.Trim();
            d.Description = i.Description;
            d.Status = i.Status;
            d.Roles = NormalizeRoles(i.Roles);
            await db.SaveChangesAsync();
            return Results.Ok(ToDto(d));
        });
        g.MapDelete("/{id:guid}", async (Guid id, AppDbContext db) =>
            await db.Demands.Where(d => d.Id == id).ExecuteDeleteAsync() > 0 ? Results.NoContent() : Results.NotFound());
    }

    private static readonly HashSet<string> ValidRoles = ["Dev", "TechLead", "Security", "Qa"];
    private static string? NormalizeRoles(string? roles)
    {
        if (string.IsNullOrWhiteSpace(roles)) return null;
        var parsed = roles.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(r => ValidRoles.Contains(r)).Distinct().ToList();
        return parsed.Count == 0 || parsed.Count == ValidRoles.Count ? null : string.Join(",", parsed);
    }

    // ---------- WorkItems ----------
    internal static WorkItemDto ToDto(WorkItem w) =>
        new(w.Id, w.DemandId, w.Title, w.Description, w.AcceptanceCriteria, w.Estimate, w.State, w.ReworkCount,
            w.BranchName, w.BlockedReason, w.BlockedFromState, w.Dependencies.Select(d => d.Id).ToList(), w.CreatedAt, w.WaitingReason, w.PullRequestUrl, w.PullRequestNumber,
            w.PushedAt, w.PushError, w.ProjectId);

    private static async Task<(IResult? Error, List<WorkItem> Deps)> ResolveAsync(WorkItemInput i, Guid? selfId, AppDbContext db)
    {
        if (string.IsNullOrWhiteSpace(i.Title)) return (Invalid(nameof(i.Title), "Informe o título."), []);
        if (!await db.Demands.AnyAsync(d => d.Id == i.DemandId)) return (Invalid(nameof(i.DemandId), "Demanda não encontrada."), []);
        var ids = (i.DependsOnIds ?? []).Distinct().ToList();
        if (selfId is { } self && ids.Contains(self)) return (Invalid(nameof(i.DependsOnIds), "Uma tarefa não pode depender dela mesma."), []);
        var deps = await db.WorkItems.Where(w => ids.Contains(w.Id)).ToListAsync();
        return deps.Count != ids.Count ? (Invalid(nameof(i.DependsOnIds), "Dependência não encontrada."), []) : (null, deps);
    }

    private static void MapWorkItems(RouteGroupBuilder g)
    {
        g.MapGet("/", async (Guid? demandId, Guid? projectId, WorkItemState? state, AppDbContext db) =>
            (await db.WorkItems.Include(w => w.Dependencies)
                .Where(w => (demandId == null || w.DemandId == demandId) && (state == null || w.State == state)
                            && (projectId == null || w.ProjectId == projectId || db.Demands.Any(d => d.Id == w.DemandId && d.ProjectId == projectId)))
                .OrderBy(w => w.CreatedAt).ToListAsync()).Select(ToDto));
        g.MapGet("/{id:guid}", async (Guid id, AppDbContext db) =>
            await db.WorkItems.Include(w => w.Dependencies).FirstOrDefaultAsync(w => w.Id == id) is { } w
                ? Results.Ok(ToDto(w)) : Results.NotFound());
        g.MapPost("/", async (WorkItemInput i, AppDbContext db, IWorkQueue queue, IWorkflowEventPublisher events) =>
        {
            var (error, deps) = await ResolveAsync(i, null, db);
            if (error is not null) return error;
            var w = new WorkItem
            {
                DemandId = i.DemandId, ProjectId = i.ProjectId, Title = i.Title.Trim(), Description = i.Description,
                AcceptanceCriteria = i.AcceptanceCriteria, Estimate = i.Estimate, State = i.State, Dependencies = deps,
            };
            db.WorkItems.Add(w);

            var demand = await db.Demands.FirstAsync(d => d.Id == i.DemandId);
            var reopened = false;
            if (demand.Status == DemandStatus.Done)
            {
                demand.Status = DemandStatus.InProgress;
                reopened = true;
            }

            await db.SaveChangesAsync();

            if (reopened)
                await events.PublishChangeAsync(demand);

            if (w.State is WorkItemState.Todo or WorkItemState.Backlog && demand.Status == DemandStatus.InProgress)
                queue.EnqueueWorkItem(w.Id);

            return Results.Created($"/api/work-items/{w.Id}", ToDto(w));
        });
        g.MapPut("/{id:guid}", async (Guid id, WorkItemInput i, AppDbContext db) =>
        {
            var w = await db.WorkItems.Include(x => x.Dependencies).FirstOrDefaultAsync(x => x.Id == id);
            if (w is null) return Results.NotFound();
            var (error, deps) = await ResolveAsync(i, id, db);
            if (error is not null) return error;
            w.DemandId = i.DemandId;
            w.ProjectId = i.ProjectId;
            w.Title = i.Title.Trim();
            w.Description = i.Description;
            w.AcceptanceCriteria = i.AcceptanceCriteria;
            w.Estimate = i.Estimate;
            w.State = i.State;
            w.Dependencies.Clear();
            w.Dependencies.AddRange(deps);
            await db.SaveChangesAsync();
            return Results.Ok(ToDto(w));
        });
        g.MapDelete("/{id:guid}", async (Guid id, AppDbContext db) =>
        {
            // Dependências de outras tarefas apontando para esta usam Restrict; remove os vínculos antes.
            await db.Database.ExecuteSqlInterpolatedAsync($"""DELETE FROM "WorkItemDependencies" WHERE "DependsOnId" = {id}""");
            return await db.WorkItems.Where(w => w.Id == id).ExecuteDeleteAsync() > 0 ? Results.NoContent() : Results.NotFound();
        });
    }

    // ---------- AgentRuns (criadas pelo orquestrador; a API só consulta) ----------
    internal static AgentRunDto ToDto(AgentRun r) =>
        new(r.Id, r.DemandId, r.WorkItemId, r.Role, r.Prompt, Secrets.MaskUrls(r.Output), r.CostUsd, r.DurationMs, r.Status, r.StartedAt, r.FinishedAt);

    private static void MapAgentRuns(RouteGroupBuilder g)
    {
        g.MapGet("/", async (Guid? workItemId, Guid? demandId, AppDbContext db) =>
            (await db.AgentRuns
                .Where(r => (workItemId == null || r.WorkItemId == workItemId) && (demandId == null || r.DemandId == demandId))
                .OrderBy(r => r.StartedAt)
                .Select(r => new { r.Id, r.DemandId, r.WorkItemId, r.Role, r.CostUsd, r.DurationMs, r.Status, r.StartedAt, r.FinishedAt })
                .ToListAsync())
            .Select(r => new AgentRunSummaryDto(r.Id, r.DemandId, r.WorkItemId, r.Role, r.CostUsd, r.DurationMs, r.Status, r.StartedAt, r.FinishedAt)));
        g.MapGet("/{id:guid}", async (Guid id, AppDbContext db) =>
            await db.AgentRuns.FindAsync(id) is { } r ? Results.Ok(ToDto(r)) : Results.NotFound());
    }

    // ---------- ReviewFindings ----------
    internal static ReviewFindingDto ToDto(ReviewFinding f) =>
        new(f.Id, f.WorkItemId, f.AgentRunId, f.Role, f.Severity, f.File, f.Line, f.Message, f.Resolved);

    private static async Task<IResult?> ValidateAsync(ReviewFindingInput i, AppDbContext db) =>
        string.IsNullOrWhiteSpace(i.Message) ? Invalid(nameof(i.Message), "Informe a mensagem.")
        : !await db.WorkItems.AnyAsync(w => w.Id == i.WorkItemId) ? Invalid(nameof(i.WorkItemId), "Tarefa não encontrada.")
        : i.AgentRunId is { } run && !await db.AgentRuns.AnyAsync(r => r.Id == run) ? Invalid(nameof(i.AgentRunId), "Execução não encontrada.")
        : null;

    private static void Apply(ReviewFinding f, ReviewFindingInput i)
    {
        f.WorkItemId = i.WorkItemId; f.AgentRunId = i.AgentRunId; f.Role = i.Role; f.Severity = i.Severity;
        f.File = i.File; f.Line = i.Line; f.Message = i.Message; f.Resolved = i.Resolved;
    }

    private static void MapFindings(RouteGroupBuilder g)
    {
        g.MapGet("/", async (Guid? workItemId, AppDbContext db) =>
            (await db.ReviewFindings.Where(f => workItemId == null || f.WorkItemId == workItemId).ToListAsync()).Select(ToDto));
        g.MapGet("/{id:guid}", async (Guid id, AppDbContext db) =>
            await db.ReviewFindings.FindAsync(id) is { } f ? Results.Ok(ToDto(f)) : Results.NotFound());
        g.MapPost("/", async (ReviewFindingInput i, AppDbContext db) =>
        {
            if (await ValidateAsync(i, db) is { } bad) return bad;
            var f = new ReviewFinding();
            Apply(f, i);
            db.ReviewFindings.Add(f);
            await db.SaveChangesAsync();
            return Results.Created($"/api/review-findings/{f.Id}", ToDto(f));
        });
        g.MapPut("/{id:guid}", async (Guid id, ReviewFindingInput i, AppDbContext db) =>
        {
            if (await ValidateAsync(i, db) is { } bad) return bad;
            if (await db.ReviewFindings.FindAsync(id) is not { } f) return Results.NotFound();
            Apply(f, i);
            await db.SaveChangesAsync();
            return Results.Ok(ToDto(f));
        });
        g.MapDelete("/{id:guid}", async (Guid id, AppDbContext db) =>
            await db.ReviewFindings.Where(f => f.Id == id).ExecuteDeleteAsync() > 0 ? Results.NoContent() : Results.NotFound());
    }

    // ---------- AgentRoleConfigs ----------
    internal static RoleConfigDto ToDto(AgentRoleConfig c) =>
        new(c.Id, c.Role, c.AdapterName, c.SystemPrompt, c.AllowedTools, c.Model, c.MaxTurns, c.ReasoningEffort);

    private static IResult? Validate(RoleConfigInput i, AgentAdapterRegistry registry) =>
        string.IsNullOrWhiteSpace(i.AdapterName) ? Invalid(nameof(i.AdapterName), "Informe o adapter.")
        : registry.TryGet(i.AdapterName.Trim()) is null ? Invalid(nameof(i.AdapterName), $"Agente \"{i.AdapterName}\" não existe.")
        : i.MaxTurns < 1 ? Invalid(nameof(i.MaxTurns), "MaxTurns deve ser ao menos 1.")
        : null;

    private static void Apply(AgentRoleConfig c, RoleConfigInput i)
    {
        c.Role = i.Role; c.AdapterName = i.AdapterName.Trim(); c.SystemPrompt = i.SystemPrompt;
        c.AllowedTools = i.AllowedTools; c.Model = i.Model; c.MaxTurns = i.MaxTurns;
        c.ReasoningEffort = i.ReasoningEffort;
    }

    private static void MapRoleConfigs(RouteGroupBuilder g)
    {
        g.MapGet("/", async (AppDbContext db) => (await db.AgentRoleConfigs.OrderBy(c => c.Role).ToListAsync()).Select(ToDto));
        g.MapGet("/{id:guid}", async (Guid id, AppDbContext db) =>
            await db.AgentRoleConfigs.FindAsync(id) is { } c ? Results.Ok(ToDto(c)) : Results.NotFound());
        g.MapPost("/", async (RoleConfigInput i, AppDbContext db, AgentAdapterRegistry registry) =>
        {
            if (Validate(i, registry) is { } bad) return bad;
            if (await db.AgentRoleConfigs.AnyAsync(c => c.Role == i.Role)) return Results.Conflict(new { error = "Já existe configuração para este papel." });
            var c = new AgentRoleConfig();
            Apply(c, i);
            db.AgentRoleConfigs.Add(c);
            await db.SaveChangesAsync();
            return Results.Created($"/api/role-configs/{c.Id}", ToDto(c));
        });
        g.MapPut("/{id:guid}", async (Guid id, RoleConfigInput i, AppDbContext db, AgentAdapterRegistry registry) =>
        {
            if (Validate(i, registry) is { } bad) return bad;
            if (await db.AgentRoleConfigs.FindAsync(id) is not { } c) return Results.NotFound();
            if (await db.AgentRoleConfigs.AnyAsync(x => x.Role == i.Role && x.Id != id)) return Results.Conflict(new { error = "Já existe configuração para este papel." });
            Apply(c, i);
            await db.SaveChangesAsync();
            return Results.Ok(ToDto(c));
        });
        g.MapDelete("/{id:guid}", async (Guid id, AppDbContext db) =>
            await db.AgentRoleConfigs.Where(c => c.Id == id).ExecuteDeleteAsync() > 0 ? Results.NoContent() : Results.NotFound());
    }
}
