import { Component, computed, effect, inject, input, signal, untracked } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { FormsModule } from '@angular/forms';
import { RouterLink } from '@angular/router';
import { MatButtonModule } from '@angular/material/button';
import { MatDialog } from '@angular/material/dialog';
import { MatSnackBar } from '@angular/material/snack-bar';
import { Observable } from 'rxjs';
import { ApiService } from '../core/api.service';
import { DiffLine, diffStats, parseDiff } from '../core/diff';
import {
  ROLE_LABEL, SEVERITY_TONE, STATE_LABEL, STATE_TONE, formatUsd, isTerminal,
} from '../core/labels';
import { Demand, Finding, Project, RunSummary, WorkItem } from '../core/models';
import { RealtimeService } from '../core/realtime.service';
import {
  ActionDialogComponent, ActionDialogData, BadgeComponent, LiveLine, LiveLogComponent, RunTimelineComponent, appendLine,
} from '../shared/shared';
import { MarkdownComponent } from '../shared/markdown.component';

const MAX_DIFF_LINES = 4000;

@Component({
  selector: 'app-task-page',
  standalone: true,
  imports: [FormsModule, RouterLink, MatButtonModule, BadgeComponent, LiveLogComponent, MarkdownComponent, RunTimelineComponent],
  template: `
    <div class="page">
      @if (item(); as w) {
        <a [routerLink]="['/demands', w.demandId]">← {{ demand()?.title ?? 'Demanda' }}</a>
        <div class="row">
          <h1>{{ w.title }}</h1>
          <app-badge [label]="stateLabel[w.state]" [tone]="stateTone[w.state]" />
          @if (w.reworkCount > 0) {
            <app-badge [label]="'retrabalho ' + w.reworkCount + '/3'" tone="warn" />
          }
          <span class="spacer"></span>
          <button class="btn btn-secondary btn-sm" type="button" (click)="startEditTask()">Editar</button>
          <span class="muted">Custo acumulado: <strong>{{ usd(totalCost()) }}</strong></span>
        </div>

        <div class="actions row">
          @if (w.state === 'Backlog') {
            <button mat-flat-button type="button" class="btn-success" (click)="approve()">Aprovar tarefa</button>
          }
          @if (w.state === 'AwaitingApproval') {
            <button mat-flat-button type="button" class="btn-success" (click)="approve()">Aprovar entrega</button>
            <button mat-flat-button type="button" class="btn-danger" (click)="reject()">Rejeitar…</button>
          }
          @if (w.state === 'Blocked') {
            <button mat-flat-button type="button" (click)="retry()">Reexecutar</button>
          }
          @if (skippable()) {
            <button mat-stroked-button type="button" (click)="skip()">Pular etapa</button>
          }
          @if (!terminal()) {
            <button mat-button type="button" (click)="cancel()">Cancelar tarefa</button>
          }
        </div>

        @if (w.waitingReason) {
          <div class="alert warn" role="status" data-testid="waiting">{{ w.waitingReason }} A tarefa continua em andamento e retoma sozinha.</div>
        }
        @if (w.state === 'Done') {
          <section class="pr" data-testid="pr">
            @if (w.pullRequestUrl) {
              <div class="alert ok" role="status">
                Pull request <a [href]="w.pullRequestUrl" target="_blank" rel="noopener noreferrer" data-testid="pr-link">#{{ w.pullRequestNumber }}</a> aberto no GitHub.
              </div>
            } @else if (canPush()) {
              <div class="row" data-testid="push">
                <strong>Branch no GitHub</strong>
                @if (w.pushedAt) {
                  <span class="muted" data-testid="pushed">publicado em {{ pushedLabel(w.pushedAt) }}</span>
                } @else {
                  <span class="muted">ainda não publicado</span>
                }
                <button mat-stroked-button type="button" [disabled]="pushing()" (click)="pushBranch()" data-testid="push-button">
                  {{ w.pushedAt ? 'Publicar de novo (git push)' : 'Publicar branch (git push)' }}
                </button>
                @if (pushing()) { <span class="muted">Enviando o branch…</span> }
              </div>
              @if (w.pushError && !w.pushedAt) {
                <div class="alert warn" role="status" data-testid="push-error">{{ w.pushError }}</div>
              }
              @if (!project()?.hasGitHubToken) {
                <p class="muted small" data-testid="pr-hint">O push usa a chave SSH do projeto (a mesma do clone). Para abrir o PR daqui, cadastre também o token do GitHub (Projetos → Editar).</p>
              } @else {
              <div class="row">
                <strong>Pull request</strong>
                <label class="muted small" for="pr-base">para a branch</label>
                <input id="pr-base" class="prbase mono" [value]="prBase()" (input)="prBase.set($any($event.target).value)"
                  [placeholder]="prDefault()" data-testid="pr-base" />
                <button mat-flat-button type="button" [disabled]="openingPr()" (click)="openPullRequest()">Abrir PR</button>
                @if (openingPr()) { <span class="muted">Publicando o branch e abrindo o PR…</span> }
              </div>
              <p class="muted small">Abre o PR do branch <span class="mono">{{ w.branchName }}</span> (publicando-o antes, se preciso); a branch de destino nunca é alterada.</p>
              }
            } @else {
              <p class="muted small" data-testid="pr-hint">Para abrir o PR daqui, cadastre o token do GitHub no projeto (Projetos → Editar → Token do GitHub para PRs).</p>
            }
          </section>
        }
        @if (w.state === 'Blocked' && w.blockedReason) {
          <div class="alert bad" role="alert"><strong>Bloqueada:</strong> {{ w.blockedReason }}
            @if (w.blockedFromState) {
              <br><small>Retry retoma de: <strong>{{ w.blockedFromState }}</strong></small>
            }
          </div>
        }
        @if (w.state === 'AwaitingApproval') {
          <div class="alert warn">QA concluído. Revise o diff abaixo e aprove ou rejeite a entrega.</div>
        }

        <div class="cols">
          <section>
            @if (!editingTask()) {
              <h2>Descrição</h2>
              <app-markdown [source]="w.description || '—'" />
              <h3>Critérios de aceite</h3>
              <app-markdown [source]="w.acceptanceCriteria || '—'" />
              @if (w.branchName) {
                <p class="muted small">Branch: <span class="mono">{{ w.branchName }}</span> · base {{ project()?.baseBranch }}</p>
              }
            } @else {
              <div class="edit-form">
                <div class="form-group">
                  <div class="form-label">Título</div>
                  <input class="form-input" style="width:100%;font-size:16px;font-weight:600" [(ngModel)]="editTaskTitle" maxlength="300" />
                </div>
                <div class="form-group">
                  <div class="form-label">Descrição</div>
                  <textarea class="form-input" style="width:100%;min-height:100px;resize:vertical" [(ngModel)]="editTaskDesc"></textarea>
                </div>
                <div class="form-group">
                  <div class="form-label">Critérios de aceite</div>
                  <textarea class="form-input" style="width:100%;min-height:80px;resize:vertical" [(ngModel)]="editTaskCriteria"></textarea>
                </div>
                <div class="form-group">
                  <div class="form-label">Estimativa</div>
                  <input class="form-input" style="width:80px" type="number" min="0" [(ngModel)]="editTaskEstimate" />
                </div>
                <div style="display:flex;gap:8px">
                  <button class="btn btn-primary btn-sm" type="button" [disabled]="!editTaskTitle.trim() || savingTask()" (click)="saveTask()">Salvar</button>
                  <button class="btn btn-secondary btn-sm" type="button" (click)="editingTask.set(false)">Cancelar</button>
                </div>
              </div>
            }
          </section>

          <section>
            <h2>Apontamentos de revisão</h2>
            @for (f of findings(); track f.id) {
              <div class="finding" [class.resolved]="f.resolved">
                <div class="row">
                  <app-badge [label]="roleLabel[f.role]" />
                  <app-badge [label]="f.severity" [tone]="severityTone[f.severity]" />
                  @if (f.file) { <span class="mono small">{{ f.file }}{{ f.line ? ':' + f.line : '' }}</span> }
                  <span class="spacer"></span>
                  <span class="muted small">{{ f.resolved ? 'tratado' : 'aberto' }}</span>
                </div>
                <app-markdown [source]="f.message" />
              </div>
            } @empty {
              <p class="muted">Nenhum apontamento.</p>
            }
          </section>
        </div>

        <h2>Ao vivo</h2>
        <app-live-log [lines]="live()" empty="Nenhuma execução em andamento." />

        <h2>Execuções <span class="muted small">· {{ runs().length }}</span></h2>
        <app-run-timeline [runs]="runs()" />

        <div class="row">
          <h2>Diff do branch</h2>
          @if (stats(); as s) {
            <span class="add">+{{ s.added }}</span> <span class="del">−{{ s.removed }}</span>
          }
          <span class="spacer"></span>
          <button mat-button type="button" (click)="loadDiff()">Atualizar</button>
        </div>
        @if (diffLines().length > 0) {
          <div class="diff mono" role="region" aria-label="Diff do branch">
            @for (l of shownDiff(); track $index) {
              <div [class]="'dl ' + l.kind">{{ l.text }}</div>
            }
            @if (diffLines().length > shownDiff().length) {
              <div class="muted">… {{ diffLines().length - shownDiff().length }} linhas omitidas.</div>
            }
          </div>
        } @else {
          <p class="muted">{{ diffLoaded() ? 'O branch ainda não tem mudanças em relação à base.' : 'Carregando…' }}</p>
        }
      } @else {
        <p class="muted">Carregando…</p>
      }
    </div>
  `,
  styles: `
    .actions { margin: .75rem 0; }
    .btn-success { background: rgba(52,211,153,.12) !important; color: var(--success) !important; border: 1px solid rgba(52,211,153,.2) !important; }
    .btn-success:hover { background: rgba(52,211,153,.2) !important; }
    .btn-danger { background: rgba(248,113,113,.12) !important; color: var(--danger) !important; border: 1px solid rgba(248,113,113,.2) !important; }
    .btn-danger:hover { background: rgba(248,113,113,.2) !important; }
    h2 { padding-bottom: .4rem; border-bottom: 1px solid var(--border); }
    .alert { padding: .6rem .9rem; border-radius: var(--radius); margin: .5rem 0; border: 1px solid transparent; }
    .alert.bad { background: rgba(248,113,113,.1); color: var(--danger); border-color: rgba(248,113,113,.2); }
    .alert.warn { background: rgba(251,191,36,.1); color: var(--warning); border-color: rgba(251,191,36,.2); }
    .alert.ok { background: rgba(52,211,153,.1); color: var(--success); border-color: rgba(52,211,153,.2); }
    .pr { margin: .5rem 0 1rem; }
    .prbase { background: var(--bg-2); color: inherit; border: 1px solid var(--border); border-radius: var(--radius-sm); padding: .4rem .6rem; min-width: 12rem; font-size: 16px; }
    .cols { display: grid; grid-template-columns: repeat(auto-fit, minmax(22rem, 1fr)); gap: 2rem; }
    .pre { white-space: pre-wrap; }
    .small { font-size: 12px; }
    .finding { background: var(--bg-1); border: 1px solid var(--border); border-left: 3px solid var(--warning); border-radius: var(--radius); padding: .6rem .8rem; margin-bottom: .5rem; transition: box-shadow .15s; }
    .finding:hover { box-shadow: var(--shadow-card); }
    .finding.resolved { opacity: .55; border-left-color: var(--text-2); }
    .diff { background: var(--bg-0); border: 1px solid var(--border); border-radius: var(--radius); padding: .5rem 0; overflow: auto; max-height: 36rem; font-size: 12px; }
    .dl { padding: 1px .75rem; white-space: pre; line-height: 1.5; }
    .dl.add { background: rgba(52,211,153,.08); color: var(--success); }
    .dl.del { background: rgba(248,113,113,.08); color: var(--danger); }
    .dl.hunk { color: var(--info); background: rgba(96,165,250,.08); font-weight: 600; }
    .dl.meta { color: var(--text-1); font-weight: 600; }
    .add { color: var(--success); } .del { color: var(--danger); }
    .edit-form { display: flex; flex-direction: column; gap: 12px; padding: 16px; background: var(--bg-1); border: 1px solid var(--border); border-radius: var(--radius); }
  `,
})
export class TaskPage {
  private readonly api = inject(ApiService);
  private readonly realtime = inject(RealtimeService);
  private readonly dialog = inject(MatDialog);
  private readonly snack = inject(MatSnackBar);

  readonly id = input.required<string>();
  readonly item = signal<WorkItem | null>(null);
  readonly demand = signal<Demand | null>(null);
  readonly project = signal<Project | null>(null);
  readonly runs = signal<RunSummary[]>([]);
  readonly findings = signal<Finding[]>([]);
  readonly live = signal<LiveLine[]>([]);
  readonly diffLines = signal<DiffLine[]>([]);
  readonly diffLoaded = signal(false);
  readonly prBase = signal('');
  readonly openingPr = signal(false);
  /** A branch de destino que vale quando o campo fica vazio: a do projeto para PRs, senão a base. */
  readonly prDefault = computed(() => this.project()?.pullRequestBaseBranch || this.project()?.baseBranch || '');

  readonly stateLabel = STATE_LABEL;
  readonly stateTone = STATE_TONE;
  readonly roleLabel = ROLE_LABEL;
  readonly severityTone = SEVERITY_TONE;
  readonly usd = formatUsd;
  readonly totalCost = computed(() => this.runs().reduce((sum, r) => sum + r.costUsd, 0));
  readonly terminal = computed(() => { const s = this.item()?.state; return !s || isTerminal(s); });
  private static readonly SKIPPABLE: Set<string> = new Set(['InDevelopment', 'ReviewerReview', 'SecurityReview', 'Qa']);
  readonly skippable = computed(() => { const s = this.item()?.state; return !!s && TaskPage.SKIPPABLE.has(s); });
  readonly stats = computed(() => (this.diffLines().length ? diffStats(this.diffLines()) : null));
  readonly editingTask = signal(false);
  readonly savingTask = signal(false);
  editTaskTitle = '';
  editTaskDesc = '';
  editTaskCriteria = '';
  editTaskEstimate = 0;
  readonly shownDiff = computed(() => this.diffLines().slice(0, MAX_DIFF_LINES));

  constructor() {
    this.realtime.bindProject(() => this.project()?.id ?? null);

    this.realtime.runEvent$.pipe(takeUntilDestroyed()).subscribe((e) => {
      if (e.workItemId !== this.id()) return;
      this.live.update((l) => appendLine(l, e));
      if (e.kind === 'run_started' || e.kind === 'run_finished') this.loadRuns();
    });
    this.realtime.workItemChanged$.pipe(takeUntilDestroyed()).subscribe((e) => {
      if (e.workItemId !== this.id()) return;
      const previous = this.item()?.state;
      this.item.update((w) => (w
        ? { ...w, state: e.state, reworkCount: e.reworkCount, blockedReason: e.blockedReason, blockedFromState: e.blockedFromState, waitingReason: e.waitingReason, branchName: e.branchName }
        : w));
      this.loadFindings();
      this.loadRuns();
      if (previous !== e.state) this.loadDiff();
    });
    this.realtime.reconnected$.pipe(takeUntilDestroyed()).subscribe(() => this.loadAll());

    effect(() => {
      this.id();
      untracked(() => this.loadAll());
    });
  }

  // ---- ações

  approve(): void {
    this.act(this.api.approve(this.id()), 'Aprovada.');
  }

  reject(): void {
    this.confirm({
      title: 'Rejeitar entrega',
      message: 'A tarefa volta ao Dev com o seu comentário como apontamento.',
      commentLabel: 'O que precisa mudar?',
      commentRequired: true,
      confirmLabel: 'Rejeitar',
    }).subscribe((comment) => {
      if (typeof comment === 'string') this.act(this.api.reject(this.id(), comment), 'Devolvida ao Dev.');
    });
  }

  readonly pushing = signal(false);

  /** Dá para publicar o branch: repositório por SSH (mesma chave do clone) ou projeto com o token do GitHub. */
  readonly canPush = computed(() => {
    const p = this.project();
    return !!p && (p.hasGitHubToken || /^(git@|ssh:\/\/)/.test(p.repositoryUrl));
  });

  pushedLabel(iso: string): string {
    return new Date(iso).toLocaleString('pt-BR', { day: '2-digit', month: '2-digit', hour: '2-digit', minute: '2-digit' });
  }

  pushBranch(): void {
    this.pushing.set(true);
    this.api.pushBranch(this.id()).subscribe({
      next: (r) => {
        this.pushing.set(false);
        this.snack.open(`Branch ${r.branch} publicado no GitHub.`, 'OK', { duration: 5000 });
        this.loadItem();
      },
      error: (err) => {
        this.pushing.set(false);
        this.snack.open(err?.error?.error ?? 'Não foi possível publicar o branch.', 'OK', { duration: 9000 });
      },
    });
  }

  openPullRequest(): void {
    this.openingPr.set(true);
    this.api.openPullRequest(this.id(), this.prBase().trim() || undefined).subscribe({
      next: (pr) => {
        this.openingPr.set(false);
        this.snack.open(pr.alreadyExisted ? `Já havia o PR #${pr.number}.` : `PR #${pr.number} aberto para ${pr.baseBranch}.`, 'OK', { duration: 5000 });
        this.loadItem();
      },
      error: (err) => {
        this.openingPr.set(false);
        this.snack.open(err?.error?.error ?? 'Não foi possível abrir o PR.', 'OK', { duration: 9000 });
      },
    });
  }

  startEditTask(): void {
    const w = this.item()!;
    this.editTaskTitle = w.title;
    this.editTaskDesc = w.description;
    this.editTaskCriteria = w.acceptanceCriteria;
    this.editTaskEstimate = w.estimate;
    this.editingTask.set(true);
  }

  saveTask(): void {
    this.savingTask.set(true);
    const w = this.item()!;
    this.api.updateWorkItem(w.id, {
      demandId: w.demandId,
      projectId: w.projectId,
      title: this.editTaskTitle.trim(),
      description: this.editTaskDesc,
      acceptanceCriteria: this.editTaskCriteria,
      estimate: this.editTaskEstimate,
      state: w.state,
    }).subscribe({
      next: (updated) => {
        this.savingTask.set(false);
        this.editingTask.set(false);
        this.item.set(updated);
        this.snack.open('Tarefa atualizada.', 'OK', { duration: 3000 });
      },
      error: () => {
        this.savingTask.set(false);
        this.snack.open('Não foi possível salvar.', 'OK', { duration: 5000 });
      },
    });
  }

  retry(): void {
    this.act(this.api.retry(this.id()), 'Tarefa retomada.');
  }

  skip(): void {
    this.act(this.api.skip(this.id()), 'Etapa pulada.');
  }

  cancel(): void {
    this.confirm({
      title: 'Cancelar tarefa',
      message: 'O agente em execução será interrompido e o worktree e o branch da tarefa serão apagados.',
      confirmLabel: 'Cancelar tarefa',
    }).subscribe((ok) => {
      if (ok) this.act(this.api.cancel(this.id()), 'Tarefa cancelada.');
    });
  }

  private confirm(data: ActionDialogData): Observable<string | true | undefined> {
    return this.dialog.open<ActionDialogComponent, ActionDialogData, string | true>(ActionDialogComponent, { data, width: '32rem' }).afterClosed();
  }

  private act(request: Observable<void>, okMessage: string): void {
    request.subscribe({
      next: () => {
        this.snack.open(okMessage, 'OK', { duration: 3000 });
        this.loadItem();
      },
      error: (err) => this.snack.open(err?.status === 409 ? 'Essa ação não vale mais para o estado atual da tarefa.' : 'Não foi possível executar a ação.', 'OK', { duration: 5000 }),
    });
  }

  // ---- carregamento

  loadDiff(): void {
    this.api.diff(this.id()).subscribe((text) => {
      this.diffLines.set(parseDiff(text));
      this.diffLoaded.set(true);
    });
  }

  private loadAll(): void {
    this.loadItem(true);
    this.loadRuns();
    this.loadFindings();
    this.loadDiff();
  }

  private loadItem(withContext = false): void {
    this.api.workItem(this.id()).subscribe((w) => {
      this.item.set(w);
      if (!withContext) return;
      this.api.demand(w.demandId).subscribe((d) => {
        this.demand.set(d);
        const pid = w.projectId ?? d.projectId;
        if (pid) this.api.project(pid).subscribe((p) => this.project.set(p));
      });
    });
  }

  private loadRuns(): void {
    this.api.runsOfWorkItem(this.id()).subscribe((r) => this.runs.set(r));
  }

  private loadFindings(): void {
    this.api.findings(this.id()).subscribe((f) => this.findings.set(f));
  }
}
