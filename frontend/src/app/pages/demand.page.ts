import { Component, computed, effect, inject, input, signal, untracked } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { FormsModule } from '@angular/forms';
import { RouterLink } from '@angular/router';
import { MatButtonModule } from '@angular/material/button';
import { MatSnackBar } from '@angular/material/snack-bar';
import { ApiService } from '../core/api.service';
import { DEMAND_LABEL, DEMAND_TONE, STATE_LABEL, STATE_TONE, formatUsd } from '../core/labels';
import { Demand, Project, RunSummary, WorkItem } from '../core/models';
import { RealtimeService } from '../core/realtime.service';
import { BadgeComponent, LiveLine, LiveLogComponent, RunTimelineComponent, appendLine } from '../shared/shared';
import { MarkdownComponent } from '../shared/markdown.component';

@Component({
  selector: 'app-demand-page',
  standalone: true,
  imports: [FormsModule, RouterLink, MatButtonModule, BadgeComponent, LiveLogComponent, MarkdownComponent, RunTimelineComponent],
  template: `
    <div class="page">
      @if (demand(); as d) {
        @if (d.projectId) {
          <a [routerLink]="['/projects', d.projectId]">← {{ project()?.name ?? 'Projeto' }}</a>
        } @else if (d.projectGroupId) {
          <a [routerLink]="['/groups', d.projectGroupId]">← {{ groupName() ?? 'Grupo' }}</a>
        }
        @if (!editingDemand()) {
          <div class="row">
            <h1>{{ d.title }}</h1>
            <app-badge [label]="demandLabel[d.status]" [tone]="demandTone[d.status]" />
            <span class="spacer"></span>
            <button class="btn btn-secondary btn-sm" type="button" (click)="startEditDemand()">Editar</button>
            @if (d.status === 'New' || d.status === 'Failed') {
              <button class="btn btn-primary" type="button" (click)="start()">
                {{ d.status === 'Failed' ? 'Reexecutar refinamento' : 'Iniciar refinamento' }}
              </button>
            }
            @if (backlogCount() > 0) {
              <button class="btn btn-primary" type="button" (click)="approvePlan()">Aprovar plano ({{ backlogCount() }})</button>
            }
          </div>
          @if (d.roles) {
            <div class="roles-info">
              <span class="muted small">Agentes:</span>
              @for (r of activeRoles(); track r) {
                <span class="role-tag">{{ r }}</span>
              }
            </div>
          }
          @if (d.description) {
            <div class="desc"><app-markdown [source]="d.description" /></div>
          }
        } @else {
          <div class="edit-form">
            <div class="form-group">
              <div class="form-label">Título</div>
              <input class="form-input" style="width:100%;font-size:18px;font-weight:600" [(ngModel)]="editTitle" maxlength="300" />
            </div>
            <div class="form-group">
              <div class="form-label">Descrição</div>
              <textarea class="form-input" style="width:100%;min-height:100px;resize:vertical" [(ngModel)]="editDescription"></textarea>
            </div>
            <div class="form-group">
              <div class="form-label">Agentes</div>
              <div class="roles-check">
                @for (r of allRoles; track r) {
                  <label class="check-label"><input type="checkbox" [checked]="editRolesSet().has(r)" (change)="toggleEditRole(r)" /> {{ r }}</label>
                }
              </div>
            </div>
            <div style="display:flex;gap:8px">
              <button class="btn btn-primary btn-sm" type="button" [disabled]="!editTitle.trim() || savingDemand()" (click)="saveDemand()">Salvar</button>
              <button class="btn btn-secondary btn-sm" type="button" (click)="editingDemand.set(false)">Cancelar</button>
            </div>
          </div>
        }
        @if (d.status === 'Failed') {
          <p class="bad-text">O Orquestrador não conseguiu produzir um plano válido. Veja a saída nas execuções abaixo e reexecute.</p>
        }

        <h2>Plano ({{ items().length }} tarefas)</h2>
        @if (items().length > 0 && backlogCount() > 0) {
          <p class="muted">O plano aguarda a sua aprovação para ser liberado ao time.</p>
        }
        <div class="items">
          @for (w of items(); track w.id) {
            <a class="item" [routerLink]="['/tasks', w.id]" [attr.data-state]="w.state">
              <div class="row">
                <strong>{{ w.title }}</strong>
                <app-badge [label]="stateLabel[w.state]" [tone]="stateTone[w.state]" />
                <span class="spacer"></span>
                @if (w.estimate) { <span class="muted">estimativa {{ w.estimate }}</span> }
              </div>
              @if (w.dependsOnIds.length > 0) {
                <div class="muted small">depende de: {{ depTitles(w) }}</div>
              }
              @if (w.acceptanceCriteria) {
                <div class="crit"><app-markdown [source]="w.acceptanceCriteria" [links]="false" /></div>
              }
            </a>
          } @empty {
            <p class="muted">Nenhuma tarefa ainda{{ d.status === 'New' ? ' — inicie o refinamento.' : '.' }}</p>
          }
        </div>

        @if (d.status === 'InProgress' || d.status === 'Done') {
          @if (!showNewTask()) {
            <button class="btn btn-secondary btn-sm" style="margin-top:8px" (click)="showNewTask.set(true)">+ Nova tarefa</button>
          } @else {
            <div class="card card-p" style="margin-top:8px">
              <form (ngSubmit)="createTask()" #taskForm="ngForm" style="display:flex;flex-direction:column;gap:10px">
                @if (d.projectGroupId) {
                  <div class="form-group">
                    <div class="form-label">Projeto *</div>
                    <select class="form-input" style="width:100%" name="taskProject" [(ngModel)]="newTaskProjectId" required>
                      <option value="" disabled>Selecione o projeto</option>
                      @for (p of groupProjects(); track p.id) {
                        <option [value]="p.id">{{ p.name }}</option>
                      }
                    </select>
                  </div>
                }
                <div class="form-group">
                  <div class="form-label">Título *</div>
                  <input class="form-input" style="width:100%" name="taskTitle" [(ngModel)]="newTaskTitle" required maxlength="300" placeholder="O que precisa ser feito" />
                </div>
                <div class="form-group">
                  <div class="form-label">Descrição</div>
                  <textarea class="form-input" style="width:100%;min-height:80px;resize:vertical" name="taskDesc" [(ngModel)]="newTaskDesc" placeholder="Detalhes da tarefa…"></textarea>
                </div>
                <div class="form-group">
                  <div class="form-label">Critérios de aceite</div>
                  <textarea class="form-input" style="width:100%;min-height:60px;resize:vertical" name="taskCriteria" [(ngModel)]="newTaskCriteria" placeholder="Como validar que a tarefa está feita…"></textarea>
                </div>
                <div style="display:flex;gap:8px;justify-content:flex-end">
                  <button class="btn btn-secondary btn-sm" type="button" (click)="showNewTask.set(false)">Cancelar</button>
                  <button class="btn btn-primary btn-sm" type="submit" [disabled]="taskForm.invalid || creatingTask()">Criar tarefa</button>
                </div>
              </form>
            </div>
          }
        }

        @if (d.status === 'InProgress' || d.status === 'Done') {
          <div class="branch-bar">
            @if (d.branchName) {
              <span class="mono small">{{ d.branchName }}</span>
            }
            @if (d.pushedAt) {
              <span class="muted small">· publicado em {{ pushedLabel(d.pushedAt) }}</span>
            }
            @if (d.pushError && !d.pushedAt) {
              <span class="bad-text small">{{ d.pushError }}</span>
            }
            <span class="spacer"></span>
            @if (canPush()) {
              <button class="btn btn-secondary btn-sm" type="button" [disabled]="pushing()" (click)="pushDemand()">
                {{ d.pushedAt ? 'Push de novo' : 'Publicar branch (git push)' }}
              </button>
            }
            @if (d.pullRequestUrl) {
              <a class="btn btn-secondary btn-sm" [href]="d.pullRequestUrl" target="_blank" rel="noopener">PR #{{ d.pullRequestNumber }}</a>
            }
          </div>
        }

        <h2>Orquestrador — ao vivo</h2>
        <app-live-log [lines]="live()" empty="Aguardando atividade do Orquestrador." />

        <h2>Execuções do refinamento <span class="muted small">· {{ usd(cost()) }}</span></h2>
        <app-run-timeline [runs]="runs()" />
      } @else {
        <p class="muted">Carregando…</p>
      }
    </div>
  `,
  styles: `
    .desc { max-width: 60rem; }
    h2 { padding-bottom: .4rem; border-bottom: 1px solid var(--border); }
    .items { display: flex; flex-direction: column; gap: .5rem; }
    .item { display: block; background: var(--bg-1); border: 1px solid var(--border); border-left: 3px solid var(--border); border-radius: var(--radius); padding: .7rem 1rem; text-decoration: none; color: inherit; transition: background .15s, border-color .15s; }
    .item:hover { background: var(--bg-hover); border-color: var(--border-active); }
    :host ::ng-deep .item[data-state="Backlog"] { border-left-color: var(--text-2); }
    :host ::ng-deep .item[data-state="InDevelopment"],
    :host ::ng-deep .item[data-state="ReviewerReview"],
    :host ::ng-deep .item[data-state="SecurityReview"],
    :host ::ng-deep .item[data-state="Qa"] { border-left-color: var(--info); }
    :host ::ng-deep .item[data-state="AwaitingApproval"] { border-left-color: var(--warning); }
    :host ::ng-deep .item[data-state="Done"] { border-left-color: var(--success); }
    :host ::ng-deep .item[data-state="Blocked"] { border-left-color: var(--danger); }
    :host ::ng-deep .item[data-state="Cancelled"] { border-left-color: var(--text-2); opacity: .6; }
    .small { font-size: 12px; }
    .crit { margin: .4rem 0 0; font-size: 13px; color: var(--text-1); }
    .bad-text { color: var(--danger); }
    .branch-bar { display: flex; align-items: center; gap: 8px; flex-wrap: wrap; padding: 10px 14px; background: var(--bg-1); border: 1px solid var(--border); border-radius: var(--radius); margin-bottom: 16px; }
    .roles-info { display: flex; align-items: center; gap: 6px; flex-wrap: wrap; margin-bottom: 8px; }
    .role-tag { font-size: 12px; padding: 2px 8px; border-radius: 4px; background: color-mix(in srgb, var(--accent) 12%, transparent); color: var(--accent); font-weight: 500; }
    .edit-form { display: flex; flex-direction: column; gap: 12px; padding: 16px; background: var(--bg-1); border: 1px solid var(--border); border-radius: var(--radius); margin-bottom: 16px; }
    .roles-check { display: flex; gap: 16px; flex-wrap: wrap; }
    .check-label { display: flex; align-items: center; gap: 4px; cursor: pointer; font-size: 14px; }
  `,
})
export class DemandPage {
  private readonly api = inject(ApiService);
  private readonly realtime = inject(RealtimeService);
  private readonly snack = inject(MatSnackBar);

  readonly id = input.required<string>();
  readonly demand = signal<Demand | null>(null);
  readonly project = signal<Project | null>(null);
  readonly groupName = signal<string | null>(null);
  readonly groupProjects = signal<{id: string; name: string}[]>([]);
  readonly items = signal<WorkItem[]>([]);
  readonly runs = signal<RunSummary[]>([]);
  readonly live = signal<LiveLine[]>([]);

  readonly demandLabel = DEMAND_LABEL;
  readonly demandTone = DEMAND_TONE;
  readonly stateLabel = STATE_LABEL;
  readonly stateTone = STATE_TONE;
  readonly usd = formatUsd;
  readonly backlogCount = computed(() => this.items().filter((i) => i.state === 'Backlog').length);
  readonly pushing = signal(false);
  readonly showNewTask = signal(false);
  readonly creatingTask = signal(false);
  newTaskTitle = '';
  newTaskDesc = '';
  newTaskCriteria = '';
  newTaskProjectId = '';
  readonly canPush = computed(() => {
    const d = this.demand();
    if (!d || (d.status !== 'InProgress' && d.status !== 'Done')) return false;
    const p = this.project();
    if (p) return p.hasGitHubToken || /^(git@|ssh:\/\/)/.test(p.repositoryUrl);
    return !!d.projectGroupId;
  });
  readonly editingDemand = signal(false);
  readonly savingDemand = signal(false);
  editTitle = '';
  editDescription = '';
  readonly editRolesSet = signal<Set<string>>(new Set());
  readonly allRoles = ['Dev', 'Reviewer', 'Security', 'Qa'];

  readonly activeRoles = computed(() => {
    const d = this.demand();
    return d?.roles ? d.roles.split(',').map(r => r.trim()).filter(Boolean) : [];
  });
  /** Só as execuções do refinamento (as das tarefas aparecem na tela de cada tarefa). */
  readonly cost = computed(() => this.runs().reduce((sum, r) => sum + r.costUsd, 0));

  constructor() {
    this.realtime.bindProject(() => this.demand()?.projectId ?? null);

    this.realtime.runEvent$.pipe(takeUntilDestroyed()).subscribe((e) => {
      if (e.demandId !== this.id() || e.workItemId !== null) return;
      this.live.update((l) => appendLine(l, e));
      if (e.kind === 'run_started' || e.kind === 'run_finished') this.loadRuns();
    });
    this.realtime.demandChanged$.pipe(takeUntilDestroyed()).subscribe((e) => {
      if (e.demandId !== this.id()) return;
      this.demand.update((d) => (d ? { ...d, status: e.status } : d));
      this.loadItems();
    });
    this.realtime.workItemChanged$.pipe(takeUntilDestroyed()).subscribe((e) => {
      if (e.demandId !== this.id()) return;
      if (!this.items().some((i) => i.id === e.workItemId)) return this.loadItems();
      this.items.update((list) => list.map((i) => (i.id === e.workItemId ? { ...i, state: e.state } : i)));
    });
    this.realtime.reconnected$.pipe(takeUntilDestroyed()).subscribe(() => this.loadAll());

    effect(() => {
      this.id();
      untracked(() => this.loadAll());
    });
  }

  depTitles(w: WorkItem): string {
    return w.dependsOnIds.map((id) => this.items().find((i) => i.id === id)?.title ?? '?').join(', ');
  }

  start(): void {
    this.api.startDemand(this.id()).subscribe({
      error: () => this.snack.open('Não foi possível iniciar o refinamento.', 'OK', { duration: 5000 }),
    });
  }

  pushDemand(): void {
    this.pushing.set(true);
    this.api.pushDemand(this.id()).subscribe({
      next: () => {
        this.pushing.set(false);
        this.loadAll();
        this.snack.open('Branch publicado.', 'OK', { duration: 4000 });
      },
      error: (err) => {
        this.pushing.set(false);
        this.snack.open(err?.error?.error ?? 'Não foi possível publicar o branch.', 'OK', { duration: 5000 });
      },
    });
  }

  pushedLabel(iso: string): string {
    return new Date(iso).toLocaleString('pt-BR', { day: '2-digit', month: '2-digit', hour: '2-digit', minute: '2-digit' });
  }

  createTask(): void {
    this.creatingTask.set(true);
    const d = this.demand()!;
    const pid = d.projectGroupId ? (this.newTaskProjectId || null) : (d.projectId ?? this.project()?.id);
    this.api.createWorkItem({
      demandId: d.id,
      projectId: pid,
      title: this.newTaskTitle.trim(),
      description: this.newTaskDesc,
      acceptanceCriteria: this.newTaskCriteria,
      state: 'Todo',
    }).subscribe({
      next: () => {
        this.creatingTask.set(false);
        this.showNewTask.set(false);
        this.newTaskTitle = '';
        this.newTaskDesc = '';
        this.newTaskCriteria = '';
        this.newTaskProjectId = '';
        this.loadAll();
        this.snack.open('Tarefa criada.', 'OK', { duration: 3000 });
      },
      error: () => {
        this.creatingTask.set(false);
        this.snack.open('Não foi possível criar a tarefa.', 'OK', { duration: 5000 });
      },
    });
  }

  startEditDemand(): void {
    const d = this.demand()!;
    this.editTitle = d.title;
    this.editDescription = d.description;
    const roles = d.roles ? d.roles.split(',').map(r => r.trim()).filter(Boolean) : [...this.allRoles];
    this.editRolesSet.set(new Set(roles));
    this.editingDemand.set(true);
  }

  toggleEditRole(role: string): void {
    this.editRolesSet.update(s => {
      const n = new Set(s);
      n.has(role) ? n.delete(role) : n.add(role);
      return n;
    });
  }

  saveDemand(): void {
    this.savingDemand.set(true);
    const d = this.demand()!;
    const rolesArr = this.allRoles.filter(r => this.editRolesSet().has(r));
    const roles = rolesArr.length === this.allRoles.length ? null : rolesArr.join(',');
    this.api.updateDemand(d.id, {
      projectId: d.projectId,
      title: this.editTitle.trim(),
      description: this.editDescription,
      roles,
    }).subscribe({
      next: (updated) => {
        this.savingDemand.set(false);
        this.editingDemand.set(false);
        this.demand.set(updated);
        this.snack.open('Demanda atualizada.', 'OK', { duration: 3000 });
      },
      error: () => {
        this.savingDemand.set(false);
        this.snack.open('Não foi possível salvar.', 'OK', { duration: 5000 });
      },
    });
  }

  approvePlan(): void {
    this.api.approvePlan(this.id()).subscribe({
      next: () => this.snack.open('Plano aprovado: as tarefas foram liberadas.', 'OK', { duration: 4000 }),
      error: () => this.snack.open('Não foi possível aprovar o plano.', 'OK', { duration: 5000 }),
    });
  }

  private loadAll(): void {
    this.api.demand(this.id()).subscribe((d) => {
      this.demand.set(d);
      if (d.projectId) this.api.project(d.projectId).subscribe((p) => this.project.set(p));
      else if (d.projectGroupId) {
        this.api.projectGroup(d.projectGroupId).subscribe((g) => this.groupName.set(g.name));
        this.api.projects().subscribe((ps) => this.groupProjects.set(ps.filter(p => p.projectGroupId === d.projectGroupId).map(p => ({ id: p.id, name: p.name }))));
      }
    });
    this.loadItems();
    this.loadRuns();
  }

  private loadItems(): void {
    this.api.workItemsOfDemand(this.id()).subscribe((i) => this.items.set(i));
  }

  private loadRuns(): void {
    this.api.runsOfDemand(this.id()).subscribe((r) => this.runs.set(r.filter((x) => x.workItemId === null)));
  }
}
