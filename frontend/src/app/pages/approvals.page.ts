import { Component, computed, inject, signal } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { RouterLink } from '@angular/router';
import { debounceTime, interval } from 'rxjs';
import { ApiService } from '../core/api.service';
import { PendingAction } from '../core/models';
import { RealtimeService } from '../core/realtime.service';
import { BadgeComponent } from '../shared/shared';

/** "há 5 min", "há 3 h", "há 2 dias": quanto tempo espera. */
export function waitingFor(iso: string | null, now: Date = new Date()): string {
  if (!iso) return '';
  const minutes = Math.max(0, Math.round((now.getTime() - new Date(iso).getTime()) / 60000));
  if (minutes < 1) return 'agora há pouco';
  if (minutes < 60) return `há ${minutes} min`;
  const hours = Math.round(minutes / 60);
  if (hours < 48) return `há ${hours} h`;
  return `há ${Math.round(hours / 24)} dias`;
}

const KIND_LABEL: Record<string, string> = {
  approval: 'Aprovação',
  blocked: 'Bloqueada',
  'push-error': 'Erro no push',
};

const KIND_TONE: Record<string, string> = {
  approval: 'badge-warn',
  blocked: 'badge-bad',
  'push-error': 'badge-bad',
};

interface ProjectGroup {
  projectId: string | null;
  project: string;
  items: PendingAction[];
}

@Component({
  selector: 'app-approvals-page',
  standalone: true,
  imports: [RouterLink, BadgeComponent],
  template: `
    <div class="content-area">
      <div class="page-header">
        <div>
          <div class="page-title">Pendências</div>
          <div class="page-subtitle">Tudo que precisa de ação humana</div>
        </div>
        <div class="header-actions">
          @if (totalCount() > 0) {
            <span style="font-size:12px;color:var(--text-2)">{{ totalCount() }} pendência{{ totalCount() === 1 ? '' : 's' }}</span>
          }
          <button class="btn btn-secondary" type="button" (click)="load()">Atualizar</button>
        </div>
      </div>

      @if (items() === null) {
        <p style="color:var(--text-2)">Carregando…</p>
      } @else if (items()!.length === 0) {
        <div class="card card-p" style="text-align:center;padding:2.5rem" data-testid="approvals-empty">
          <strong>Nenhuma pendência.</strong>
          <div style="color:var(--text-2);margin-top:4px">Quando uma tarefa precisar de ação humana, ela aparece aqui.</div>
        </div>
      } @else {
        <!-- filtros por tipo -->
        <div style="display:flex;gap:6px;margin-bottom:16px;flex-wrap:wrap">
          <button class="btn btn-sm" [class]="filter() === null ? 'btn-primary' : 'btn-secondary'" (click)="filter.set(null)">
            Todas <span class="count">{{ items()!.length }}</span>
          </button>
          @for (f of filters(); track f.kind) {
            <button class="btn btn-sm" [class]="filter() === f.kind ? 'btn-primary' : 'btn-secondary'" (click)="filter.set(f.kind)">
              {{ f.label }} <span class="count">{{ f.count }}</span>
            </button>
          }
        </div>

        @for (g of groups(); track g.projectId) {
          <div class="section-title">
            @if (g.projectId) {
              <a [routerLink]="['/projects', g.projectId]" style="color:inherit;text-decoration:none">{{ g.project }}</a>
            } @else {
              <span>{{ g.project || 'Sem projeto' }}</span>
            }
            <span class="count">{{ g.items.length }}</span>
          </div>
          <div style="display:flex;flex-direction:column;gap:8px;margin-bottom:24px" data-testid="approvals-project">
            @for (a of g.items; track a.id) {
              <div class="card card-p" data-testid="approval-item">
                <div style="display:flex;align-items:center;gap:10px;flex-wrap:wrap">
                  <span class="badge" [class]="kindTone(a.kind)">{{ kindLabel(a.kind) }}</span>
                  <div style="flex:1;min-width:0">
                    <a [routerLink]="['/tasks', a.id]" style="font-size:14px;font-weight:500;color:var(--text-0);text-decoration:none">{{ a.title }}</a>
                    <div style="font-size:12px;color:var(--text-2);overflow:hidden;text-overflow:ellipsis">
                      {{ a.demand }}@if (a.branchName) { · <span style="font-family:var(--mono)">{{ a.branchName }}</span> } · {{ waited(a) }}
                    </div>
                    @if (a.detail) {
                      <div style="font-size:12px;color:var(--danger);margin-top:4px;overflow:hidden;text-overflow:ellipsis">{{ a.detail }}</div>
                    }
                  </div>
                  <div style="display:flex;gap:6px;flex-shrink:0">
                    @if (a.reworkCount > 0) { <span class="badge badge-warn">retrabalho {{ a.reworkCount }}</span> }
                    @if (a.kind === 'approval') {
                      <a [routerLink]="['/tasks', a.id]" class="btn btn-success btn-sm">Aprovar</a>
                      <a [routerLink]="['/tasks', a.id]" class="btn btn-danger btn-sm">Rejeitar</a>
                    } @else {
                      <a [routerLink]="['/tasks', a.id]" class="btn btn-secondary btn-sm">Ver tarefa</a>
                    }
                  </div>
                </div>
              </div>
            }
          </div>
        }
      }
    </div>
  `,
  styles: `
    .content-area { padding: 24px; max-width: 1200px; }
    @media (max-width: 639px) { .content-area { padding: 16px; } }
  `,
})
export class ApprovalsPage {
  private readonly api = inject(ApiService);
  private readonly realtime = inject(RealtimeService);

  readonly items = signal<PendingAction[] | null>(null);
  readonly totalCount = signal(0);
  readonly filter = signal<string | null>(null);

  readonly filters = computed(() => {
    const all = this.items() ?? [];
    const counts = new Map<string, number>();
    for (const a of all) counts.set(a.kind, (counts.get(a.kind) ?? 0) + 1);
    return [...counts.entries()]
      .map(([kind, count]) => ({ kind, label: KIND_LABEL[kind] ?? kind, count }))
      .filter((f) => f.count > 0);
  });

  readonly groups = computed(() => {
    const f = this.filter();
    const filtered = (this.items() ?? []).filter((a) => f === null || a.kind === f);
    const byProject = new Map<string, ProjectGroup>();
    for (const a of filtered) {
      const key = a.projectId ?? '__none__';
      const g = byProject.get(key) ?? { projectId: a.projectId, project: a.project, items: [] };
      g.items.push(a);
      byProject.set(key, g);
    }
    return [...byProject.values()];
  });

  constructor() {
    this.load();
    this.realtime.workItemChanged$.pipe(debounceTime(500), takeUntilDestroyed()).subscribe(() => this.load());
    interval(60_000).pipe(takeUntilDestroyed()).subscribe(() => this.load());
  }

  load(): void {
    this.api.pendingActions().subscribe({
      next: (r) => {
        this.items.set(r.items);
        this.totalCount.set(r.totalCount);
      },
      error: () => undefined,
    });
  }

  waited(a: PendingAction): string {
    return 'aguardando ' + waitingFor(a.waitingSince ?? a.createdAt);
  }

  kindLabel(kind: string): string {
    return KIND_LABEL[kind] ?? kind;
  }

  kindTone(kind: string): string {
    return KIND_TONE[kind] ?? 'badge-idle';
  }
}
