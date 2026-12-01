import { Component, inject, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { Router } from '@angular/router';
import { ApiService, AuthService, errorMessage } from '../core/api.service';

type Mode = 'login' | 'register' | 'forgot';

@Component({
  selector: 'app-login',
  imports: [FormsModule],
  template: `
    <div class="wrap">
      <form class="card cyan box" (ngSubmit)="submit()">
        <div class="kicker">Duelyst</div>
        <h1>{{ title() }}</h1>
        <p class="muted">
          {{ mode() === 'forgot'
            ? 'Entre l\\'email de ton compte, on t\\'envoie un lien pour choisir un nouveau mot de passe.'
            : 'Des séries de 1v1 entre amis, arbitrées automatiquement.' }}
        </p>

        @if (mode() === 'register') {
          <div class="field">
            <label for="name">Pseudo</label>
            <input id="name" class="input" name="name" [(ngModel)]="displayName" required autocomplete="nickname" />
          </div>
        }
        <div class="field">
          <label for="email">Email</label>
          <input id="email" class="input" type="email" name="email" [(ngModel)]="email" required autocomplete="email" />
        </div>
        @if (mode() !== 'forgot') {
          <div class="field">
            <div class="label-row">
              <label for="pwd">Mot de passe</label>
              @if (mode() === 'login') {
                <button type="button" class="link" (click)="setMode('forgot')">Mot de passe oublié ?</button>
              }
            </div>
            <input id="pwd" class="input" type="password" name="pwd" [(ngModel)]="password" required minlength="8"
              [autocomplete]="mode() === 'login' ? 'current-password' : 'new-password'" />
          </div>
        }
        @if (error()) {
          <div class="error-text">{{ error() }}</div>
        }
        @if (sentTo()) {
          <div class="ok-text" role="status">
            Si un compte existe pour {{ sentTo() }}, un lien vient d'être envoyé. Il est valable 1 heure, pense à regarder les spams.
          </div>
        } @else {
          <button class="btn primary big" [disabled]="busy()">{{ submitLabel() }}</button>
        }
        <button type="button" class="btn ghost" (click)="setMode(mode() === 'login' ? 'register' : 'login')">
          {{ mode() === 'login' ? 'Pas encore de compte ? Inscription' : mode() === 'register' ? 'Déjà un compte ? Connexion' : 'Retour à la connexion' }}
        </button>
      </form>
    </div>
  `,
  styles: `
    .wrap { min-height: 100%; display: grid; place-items: center; padding: 24px;
      background: radial-gradient(circle at 20% 20%, rgba(25, 227, 255, 0.08), transparent 40%), radial-gradient(circle at 80% 80%, rgba(255, 51, 102, 0.08), transparent 40%); }
    .box { width: 100%; max-width: 420px; display: flex; flex-direction: column; gap: 16px; padding: 32px; }
    h1 { font-size: 36px; }
    p { margin: 0; }
    .label-row { display: flex; justify-content: space-between; align-items: baseline; gap: 12px; }
    .link { background: none; border: 0; padding: 0; color: var(--cyan); font: inherit; font-size: 13px; cursor: pointer; }
    .link:hover { text-decoration: underline; }
    .ok-text { padding: 12px 14px; border-radius: var(--radius); font-size: 14px; line-height: 1.45;
      background: var(--cyan-dim); border: 1px solid rgba(25, 227, 255, 0.35); }
  `,
})
export class LoginPage {
  private readonly auth = inject(AuthService);
  private readonly api = inject(ApiService);
  private readonly router = inject(Router);
  protected readonly mode = signal<Mode>('login');
  protected readonly busy = signal(false);
  protected readonly error = signal('');
  /** Email auquel le lien a été envoyé (mode « mot de passe oublié »). */
  protected readonly sentTo = signal('');
  protected email = '';
  protected password = '';
  protected displayName = '';

  protected title() {
    return { login: 'Connexion', register: 'Créer un compte', forgot: 'Mot de passe oublié' }[this.mode()];
  }

  protected submitLabel() {
    return { login: 'Se connecter', register: 'Créer mon compte', forgot: 'Envoyer le lien' }[this.mode()];
  }

  setMode(mode: Mode) {
    this.mode.set(mode);
    this.error.set('');
    this.sentTo.set('');
  }

  async submit() {
    this.busy.set(true);
    this.error.set('');
    try {
      if (this.mode() === 'forgot') {
        await this.api.forgotPassword(this.email);
        this.sentTo.set(this.email.trim());
        return;
      }
      if (this.mode() === 'login') await this.auth.login(this.email, this.password);
      else await this.auth.register(this.email, this.password, this.displayName);
      void this.router.navigateByUrl('/');
    } catch (e) {
      this.error.set(errorMessage(e));
    } finally {
      this.busy.set(false);
    }
  }
}
