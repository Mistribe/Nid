import { screen, waitFor, within } from '@testing-library/react';
import { http, HttpResponse } from 'msw/http';
import { describe, expect, it } from 'vitest';
import { expectNoAxeViolations } from '@/test/axe';
import { adminCapabilities } from '@/test/fixtures';
import { renderApp } from '@/test/renderApp';
import { server } from '@/test/server';
import { toasts } from '@/test/toasts';

// As the server and the worker's console give it: groups of four.
const FINGERPRINT = Array.from({ length: 16 }, (_, i) => `a${i.toString(16)}12`).join(' ');
const ROTATED = 'ef56 '.repeat(16).trim();

const worker = (over: Record<string, unknown> = {}) => ({
  id: 'w1', name: 'Serveur du salon', url: 'https://worker:8443', placement: 'local', proxyDeclared: false, safe: false, status: 'active',
  keyFingerprint: FINGERPRINT, nidKeyFingerprint: 'cd34'.repeat(16), nidKeyRotationOverdue: false, softwareVersion: '1.0.0',
  lastSeenAt: '2026-11-22T08:00:00+00:00', createdAt: '2026-11-20T08:00:00+00:00', pairedAt: '2026-11-20T08:05:00+00:00', load: 2, ...over,
});

const USES = ['chat', 'extract', 'embed', 'decide'].map((use) => ({ use, mode: 'self_hosted', model: null as string | null }));

const PROFILE = {
  id: 'anthropic-claude', provider: 'anthropic', tier: 'paid', host: 'api.anthropic.com', model: 'claude-opus-5-5', trainsOnData: false,
  humanReview: true as boolean | null, retentionDays: 30 as number | null, termsUrl: 'https://www.anthropic.com/legal/commercial-terms', reviewedOn: '2026-11-22', reviewDue: false,
  eligible: true, enabled: false, keyHint: null as string | null, suspended: false, capabilities: ['chat'],
};

const BUDGET = { monthlyBudgetEur: '20.00', month: '2026-11-01', spentEur: '16.50', reservedEur: '0.40', remainingEur: '3.10', status: 'alert' };

function serve(workers: unknown[], allowed = false, uses = USES, profile: typeof PROFILE | (typeof PROFILE)[] = PROFILE, allowedKinds: string[] = []) {
  server.use(
    http.get('*/api/v1/ai/budget', () => HttpResponse.json(BUDGET)),
    http.get('*/api/v1/ai/cloud', () => HttpResponse.json({ region: 'eea_ch_uk', profiles: [profile].flat() })),
    http.get('*/api/v1/ai/workers', () => HttpResponse.json({ workers })),
    http.get('*/api/v1/ai/settings', () => HttpResponse.json({ remoteWorkersAllowed: allowed, uses, allowedKinds, conversationRetentionDays: 30 })),
    http.get('*/api/v1/ai/models', () => HttpResponse.json({ models: [{ name: 'llama3.2', capability: 'chat', workers: 1 }] })),
    http.get('*/api/v1/ai/assistant/me', () => HttpResponse.json({ enabled: false, offsiteDefault: 'ask', cloudPossible: false })),
  );
}

/** A provider's button in the table (the phone's list holds it too). */
const providerButton = async (name: string) => within(await screen.findByRole('table', { name: 'Fournisseurs cloud' })).getByRole('button', { name });

describe('Administration › IA', () => {
  it('lists the workers: where they run, whether they are safe, their state and load', async () => {
    serve([worker(), worker({ id: 'w2', name: 'Box', placement: 'remote', proxyDeclared: true, safe: true, status: 'pending', lastSeenAt: null, load: 0, softwareVersion: null })]);
    const { container } = await renderApp('/admin/ai?tab=workers', { capabilities: adminCapabilities });

    const salon = await screen.findByRole('row', { name: /Serveur du salon/ });
    expect(salon).toHaveTextContent('Local');
    expect(salon).toHaveTextContent('Actif');
    expect(salon).toHaveTextContent('1.0.0');
    const box = screen.getByRole('row', { name: /Box/ });
    expect(box).toHaveTextContent('Distant, derrière un proxy');
    expect(box).toHaveTextContent('Oui');
    expect(box).toHaveTextContent('À appairer');
    expect(box).toHaveTextContent('jamais vu');
    expect(screen.getByRole('link', { name: 'IA' })).toHaveAttribute('aria-current', 'page');
    await expectNoAxeViolations(container);
  });

  it('says how to start a worker when there is none', async () => {
    serve([]);
    await renderApp('/admin/ai?tab=workers', { capabilities: adminCapabilities });

    expect(await screen.findByRole('heading', { name: 'Aucun worker' })).toBeInTheDocument();
    expect(screen.getByText(/docker compose --profile worker up -d worker/)).toBeInTheDocument();
  });

  it('pairs a worker: its address, then the fingerprint to compare and the code', async () => {
    serve([]);
    const registered: unknown[] = [];
    const paired: unknown[] = [];
    server.use(
      http.post('*/api/v1/ai/workers', async ({ request }) => {
        registered.push(await request.json());
        return HttpResponse.json({ id: 'w9', fingerprint: FINGERPRINT }, { status: 201 });
      }),
      http.post('*/api/v1/ai/workers/w9/pair', async ({ request }) => {
        paired.push(await request.json());
        return HttpResponse.json(worker({ id: 'w9', name: 'worker' }));
      }),
    );
    const { user } = await renderApp('/admin/ai?tab=workers', { capabilities: adminCapabilities });

    await user.click((await screen.findAllByRole('button', { name: 'Ajouter un worker' }))[0]!);
    const dialog = await screen.findByRole('dialog', { name: 'Ajouter un worker' });
    expect(within(dialog).getByLabelText('Adresse du worker')).toHaveValue('https://worker:8443');
    await user.click(within(dialog).getByRole('button', { name: 'Continuer' }));

    expect(await within(dialog).findByText(FINGERPRINT)).toBeInTheDocument();
    await user.type(within(dialog).getByLabelText("Code d’appairage"), 'abcd-efgh');
    await user.click(within(dialog).getByRole('button', { name: 'Appairer' }));

    await waitFor(() => expect(toasts()).toHaveTextContent('worker est appairé.'));
    expect(registered).toEqual([{ url: 'https://worker:8443', name: 'worker', placement: 'local', proxyDeclared: false }]);
    expect(paired).toEqual([{ fingerprint: FINGERPRINT, code: 'abcd-efgh' }]);
  });

  it("says in words why the worker was not added", async () => {
    serve([]);
    server.use(http.post('*/api/v1/ai/workers', () =>
      HttpResponse.json({ status: 409, code: 'ai.worker_unreachable', detail: 'Unreachable.' }, { status: 409 })));
    const { user } = await renderApp('/admin/ai?tab=workers', { capabilities: adminCapabilities });

    await user.click((await screen.findAllByRole('button', { name: 'Ajouter un worker' }))[0]!);
    const dialog = await screen.findByRole('dialog');
    await user.click(within(dialog).getByRole('button', { name: 'Continuer' }));

    expect(await within(dialog).findByRole('alert')).toHaveTextContent("Nid n’arrive pas à joindre le worker à cette adresse.");
  });

  it('says which field is missing', async () => {
    serve([]);
    server.use(http.post('*/api/v1/ai/workers', () => HttpResponse.json(
      { status: 422, detail: 'Invalid.', errors: [{ detail: 'This field is required.', pointer: '#/url', code: 'request.required' }] }, { status: 422 })));
    const { user } = await renderApp('/admin/ai?tab=workers', { capabilities: adminCapabilities });

    await user.click((await screen.findAllByRole('button', { name: 'Ajouter un worker' }))[0]!);
    const dialog = await screen.findByRole('dialog');
    await user.clear(within(dialog).getByLabelText('Adresse du worker'));
    await user.click(within(dialog).getByRole('button', { name: 'Continuer' }));

    await waitFor(() => expect(within(dialog).getByLabelText('Adresse du worker')).toHaveAccessibleDescription(/Indiquez l’adresse du worker/));
  });

  it('asks the address again for a worker whose key Nid never read', async () => {
    serve([worker({ status: 'pending', keyFingerprint: '', url: 'https://grenier:8443', name: 'Grenier' })]);
    const { user } = await renderApp('/admin/ai?tab=workers', { capabilities: adminCapabilities });

    await user.click(within(await screen.findByRole('row', { name: /Grenier/ })).getByRole('button', { name: 'Actions pour Grenier' }));
    await user.click(await screen.findByRole('menuitem', { name: 'Appairer' }));

    const dialog = await screen.findByRole('dialog');
    expect(within(dialog).getByLabelText('Adresse du worker')).toHaveValue('https://grenier:8443');
    expect(within(dialog).getByLabelText('Nom')).toHaveValue('Grenier');
  });

  it('resumes a worker left before its code', async () => {
    serve([worker({ status: 'pending' })]);
    const { user } = await renderApp('/admin/ai?tab=workers', { capabilities: adminCapabilities });

    await user.click(within(await screen.findByRole('row', { name: /Serveur du salon/ })).getByRole('button', { name: 'Actions pour Serveur du salon' }));
    await user.click(await screen.findByRole('menuitem', { name: 'Appairer' }));

    const dialog = await screen.findByRole('dialog');
    expect(within(dialog).getByText(FINGERPRINT)).toBeInTheDocument();
    expect(within(dialog).getByLabelText("Code d’appairage")).toBeInTheDocument();
  });

  it("sets how long the assistant's conversations are kept, 1 to 365 days", async () => {
    serve([worker()]);
    const saved: unknown[] = [];
    server.use(http.put('*/api/v1/ai/settings/conversation-retention', async ({ request }) => {
      saved.push(await request.json());
      return HttpResponse.json({ remoteWorkersAllowed: false, uses: USES, conversationRetentionDays: 7 });
    }));
    const { user } = await renderApp('/admin/ai?tab=settings', { capabilities: adminCapabilities });

    const field = await screen.findByRole('textbox', { name: "Conserver les conversations de l’assistant (jours)" });
    const save = screen.getByRole('button', { name: 'Enregistrer la durée' });
    expect(field).toHaveValue('30');
    expect(save).toBeDisabled();
    await user.clear(field);
    await user.type(field, '400');
    expect(save).toBeDisabled();
    await user.clear(field);
    await user.type(field, '7');
    await user.click(save);

    await waitFor(() => expect(saved).toEqual([{ days: 7 }]));
  });

  it('marks a worker safe and opens remote workers, each after a confirmation', async () => {
    serve([worker()]);
    const safe: unknown[] = [];
    const remote: unknown[] = [];
    server.use(
      http.put('*/api/v1/ai/workers/w1/safe', async ({ request }) => { safe.push(await request.json()); return HttpResponse.json(worker({ safe: true })); }),
      http.put('*/api/v1/ai/settings/remote-workers', async ({ request }) => { remote.push(await request.json()); return HttpResponse.json({ remoteWorkersAllowed: true, uses: USES }); }),
    );
    const { user } = await renderApp('/admin/ai?tab=workers', { capabilities: adminCapabilities });

    await user.click(within(await screen.findByRole('row', { name: /Serveur du salon/ })).getByRole('button', { name: 'Actions pour Serveur du salon' }));
    const menu = await screen.findByRole('menu');
    await user.click(within(menu).getByRole('menuitem', { name: 'Marquer sûr' }));
    const safeConfirm = await screen.findByRole('alertdialog');
    expect(safeConfirm).toHaveTextContent('libellés bancaires');
    expect(safe).toEqual([]);
    await user.click(within(safeConfirm).getByRole('button', { name: 'Confirmer' }));
    await waitFor(() => expect(safe).toEqual([{ safe: true }]));

    await user.click(screen.getByRole('tab', { name: 'Réglages' }));
    await user.click(await screen.findByRole('switch', { name: 'Autoriser les workers distants' }));
    const remoteConfirm = await screen.findByRole('alertdialog');
    expect(remote).toEqual([]);
    await user.click(within(remoteConfirm).getByRole('button', { name: 'Confirmer' }));
    await waitFor(() => expect(remote).toEqual([{ allowed: true }]));
  });

  it('tests a worker and points to its job', async () => {
    serve([worker()]);
    server.use(http.post('*/api/v1/ai/workers/w1/test', () => HttpResponse.json({ frames: 1, jobId: 'j1' })));
    const { user } = await renderApp('/admin/ai?tab=workers', { capabilities: adminCapabilities });

    await user.click(within(await screen.findByRole('row', { name: /Serveur du salon/ })).getByRole('button', { name: 'Actions pour Serveur du salon' }));
    await user.click(await screen.findByRole('menuitem', { name: 'Tester' }));

    await waitFor(() => expect(toasts()).toHaveTextContent('Test réussi : 1 morceau reçu.'));
    expect(within(toasts()).getByRole('button', { name: 'Voir les tâches' })).toBeInTheDocument();
  });

  it('revokes a worker after a confirmation', async () => {
    serve([worker()]);
    let revoked = 0;
    server.use(http.post('*/api/v1/ai/workers/w1/revoke', () => { revoked++; return HttpResponse.json(worker({ status: 'revoked' })); }));
    const { user } = await renderApp('/admin/ai?tab=workers', { capabilities: adminCapabilities });

    await user.click(within(await screen.findByRole('row', { name: /Serveur du salon/ })).getByRole('button', { name: 'Actions pour Serveur du salon' }));
    await user.click(await screen.findByRole('menuitem', { name: 'Révoquer' }));
    const confirm = await screen.findByRole('alertdialog');
    expect(confirm).toHaveTextContent('Nid n’enverra plus rien à Serveur du salon.');
    await user.click(within(confirm).getByRole('button', { name: 'Confirmer' }));

    await waitFor(() => expect(revoked).toBe(1));
  });

  it('revokes a worker never paired without asking to unpair it', async () => {
    serve([worker({ status: 'pending' })]);
    const { user } = await renderApp('/admin/ai?tab=workers', { capabilities: adminCapabilities });

    await user.click(within(await screen.findByRole('row', { name: /Serveur du salon/ })).getByRole('button', { name: 'Actions pour Serveur du salon' }));
    await user.click(await screen.findByRole('menuitem', { name: 'Révoquer' }));

    expect(await screen.findByRole('alertdialog')).not.toHaveTextContent('unpair');
  });

  it('lets an admin pick the model of a use among those the workers declare', async () => {
    serve([worker()]);
    const sent: unknown[] = [];
    server.use(http.put('*/api/v1/ai/settings/uses/chat/model', async ({ request }) => {
      sent.push(await request.json());
      return HttpResponse.json({ remoteWorkersAllowed: false, uses: USES });
    }));
    const { user } = await renderApp('/admin/ai', { capabilities: adminCapabilities });

    const assistant = (await screen.findByRole('heading', { name: 'Assistant' })).parentElement!;
    await user.click(within(assistant).getByRole('combobox', { name: 'Modèle' }));
    await user.click(await screen.findByRole('option', { name: 'llama3.2 (1 worker)' }));

    await waitFor(() => expect(sent).toEqual([{ model: 'llama3.2' }]));
    await waitFor(() => expect(toasts()).toHaveTextContent('Réglage enregistré.'));
  });

  it('shows category suggestions on the search model, not a model to pick (#450)', async () => {
    serve([worker()], false, USES.map((u) => (u.use === 'embed' ? { ...u, model: 'bge-m3:latest' } : u)));
    await renderApp('/admin/ai', { capabilities: adminCapabilities });

    const decide = (await screen.findByRole('heading', { name: 'Suggestions de catégories' })).parentElement!;
    expect(within(decide).queryByRole('combobox', { name: 'Modèle' })).not.toBeInTheDocument();
    expect(within(decide).getByRole('textbox', { name: 'Modèle' })).toHaveValue('bge-m3:latest (celui de la recherche par le sens)');
    expect(within(decide).getByRole('textbox', { name: 'Modèle' })).toHaveAttribute('readonly');
  });

  it('turns a use off', async () => {
    serve([worker()], false, USES.map((u) => (u.use === 'chat' ? { ...u, model: 'llama3.2' } : u)));
    const sent: unknown[] = [];
    server.use(http.put('*/api/v1/ai/settings/uses/chat', async ({ request }) => {
      sent.push(await request.json());
      return HttpResponse.json({ remoteWorkersAllowed: false, uses: USES });
    }));
    const { user } = await renderApp('/admin/ai', { capabilities: adminCapabilities });

    const assistant = (await screen.findByRole('heading', { name: 'Assistant' })).parentElement!;
    await user.click(within(assistant).getByRole('combobox', { name: 'Réglage' }));
    await user.click(await screen.findByRole('option', { name: 'Désactivé' }));

    await waitFor(() => expect(sent).toEqual([{ mode: 'off' }]));
  });

  it("lets an admin enter a provider's key, which never comes back", async () => {
    serve([worker()]);
    const sent: unknown[] = [];
    server.use(http.put('*/api/v1/ai/cloud/keys/anthropic', async ({ request }) => {
      sent.push(await request.json());
      serve([worker()], false, USES, { ...PROFILE, keyHint: 'WXYZ' });
      return HttpResponse.json({ region: 'eea_ch_uk', profiles: [{ ...PROFILE, keyHint: 'WXYZ' }] });
    }));
    const { user } = await renderApp('/admin/ai?tab=cloud', { capabilities: adminCapabilities });

    await user.click(await providerButton('Configurer Anthropic'));
    const dialog = await screen.findByRole('dialog', { name: 'Anthropic' });
    // Nothing to enable without a key; its terms are there to read first.
    expect(within(dialog).queryByRole('switch')).not.toBeInTheDocument();
    expect(dialog).toHaveTextContent('Demandes conservées 30 jours chez le fournisseur');
    await user.type(within(dialog).getByLabelText("Clé d’API"), 'sk-ant-0123456789abcdef-WXYZ');
    await user.click(within(dialog).getByRole('button', { name: 'Enregistrer la clé' }));

    await waitFor(() => expect(sent).toEqual([{ key: 'sk-ant-0123456789abcdef-WXYZ' }]));
    await waitFor(() => expect(toasts()).toHaveTextContent('Clé enregistrée.'));
    // The dialog goes on: the key is named by its end only, and the model may now be enabled.
    expect(await within(dialog).findByText('Clé enregistrée : •••• WXYZ')).toBeInTheDocument();
    expect(within(dialog).queryByLabelText("Clé d’API")).not.toBeInTheDocument();
    expect(within(dialog).getByRole('switch', { name: 'Assistant' })).not.toBeChecked();
  });

  it('says why a key is refused and keeps what was typed', async () => {
    serve([worker()]);
    server.use(http.put('*/api/v1/ai/cloud/keys/anthropic', () => HttpResponse.json(
      { status: 422, detail: 'Invalid.', errors: [{ detail: 'This does not look like an API key.', pointer: '#/key', code: 'ai.invalid_key' }] }, { status: 422 })));
    const { user } = await renderApp('/admin/ai?tab=cloud', { capabilities: adminCapabilities });

    await user.click(await providerButton('Configurer Anthropic'));
    const dialog = await screen.findByRole('dialog', { name: 'Anthropic' });
    await user.type(within(dialog).getByLabelText("Clé d’API"), 'court');
    await user.click(within(dialog).getByRole('button', { name: 'Enregistrer la clé' }));

    await waitFor(() => expect(within(dialog).getByLabelText("Clé d’API")).toHaveAccessibleDescription(/Cette clé n’est pas valable/));
    expect(within(dialog).getByLabelText("Clé d’API")).toHaveValue('court');
  });

  it('closes a provider on the first Escape, and gives the focus back to its row', async () => {
    serve([worker()]);
    const { user } = await renderApp('/admin/ai?tab=cloud', { capabilities: adminCapabilities });

    const open = await providerButton('Configurer Anthropic');
    await user.click(open);
    expect(await screen.findByRole('group', { name: 'Clé du fournisseur' })).toHaveFocus();
    await user.keyboard('{Escape}');

    await waitFor(() => expect(screen.queryByRole('dialog')).not.toBeInTheDocument());
    await waitFor(() => expect(open).toHaveFocus());
  });

  it('forgets a key after a confirmation', async () => {
    serve([worker()], false, USES, { ...PROFILE, keyHint: 'WXYZ', enabled: true });
    let revoked = 0;
    server.use(http.delete('*/api/v1/ai/cloud/keys/anthropic', () => { revoked++; return HttpResponse.json({ region: 'eea_ch_uk', profiles: [PROFILE] }); }));
    const { user } = await renderApp('/admin/ai?tab=cloud', { capabilities: adminCapabilities });

    await user.click(await providerButton('Gérer Anthropic'));
    await user.click(within(await screen.findByRole('dialog', { name: 'Anthropic' })).getByRole('button', { name: 'Retirer la clé' }));
    const confirm = await screen.findByRole('alertdialog');
    expect(confirm).toHaveTextContent('La clé est oubliée et Anthropic est désactivé.');
    expect(revoked).toBe(0);
    await user.click(within(confirm).getByRole('button', { name: 'Confirmer' }));

    await waitFor(() => expect(revoked).toBe(1));
  });

  it('gives each provider one row, whatever its number of models', async () => {
    const gpt = { ...PROFILE, id: 'openai-gpt', provider: 'openai', model: 'gpt-x', keyHint: 'WXYZ', enabled: true };
    const embed = { ...gpt, id: 'openai-embed', model: 'embed-x', enabled: false, capabilities: ['embed'], suspended: true };
    serve([], false, USES, [gpt, PROFILE, embed]);
    const { container } = await renderApp('/admin/ai?tab=cloud', { capabilities: adminCapabilities });

    const table = await screen.findByRole('table', { name: 'Fournisseurs cloud' });
    const rows = within(table).getAllByRole('row').slice(1);
    expect(rows).toHaveLength(2);
    expect(rows[0]).toHaveTextContent(/OpenAI.*Assistant, Recherche par le sens.*•••• WXYZ.*1 activé sur 2.*En pause après des échecs/);
    expect(rows[1]).toHaveTextContent(/Anthropic.*Assistant.*—.*À configurer/);
    await expectNoAxeViolations(container);
  });

  it('says the terms under each model when they differ, once when they do not', async () => {
    const gpt = { ...PROFILE, id: 'openai-gpt', provider: 'openai', model: 'gpt-x', keyHint: 'WXYZ' };
    const embed = { ...gpt, id: 'openai-embed', model: 'embed-x', capabilities: ['embed'] };
    serve([], false, USES, [gpt, embed]);
    const { user } = await renderApp('/admin/ai?tab=cloud', { capabilities: adminCapabilities });
    await user.click(await providerButton('Gérer OpenAI'));
    expect(within(await screen.findByRole('dialog', { name: 'OpenAI' })).getAllByRole('link', { name: 'Lire les conditions' })).toHaveLength(1);

    serve([], false, USES, [gpt, { ...embed, retentionDays: 90 }]);
    await user.click(within(screen.getByRole('dialog', { name: 'OpenAI' })).getByRole('switch', { name: 'Assistant' }));
    server.use(http.post('*/api/v1/ai/cloud/profiles/openai-gpt/enable', () => HttpResponse.json({ region: 'eea_ch_uk', profiles: [] })));
    await user.click(within(await screen.findByRole('alertdialog')).getByRole('button', { name: 'Confirmer' }));
    await waitFor(() => expect(within(screen.getByRole('dialog', { name: 'OpenAI' })).getAllByRole('link', { name: 'Lire les conditions' })).toHaveLength(2));
    expect(screen.getByRole('dialog', { name: 'OpenAI' })).toHaveTextContent('Demandes conservées 90 jours chez le fournisseur');
  });

  it('offers nothing to enable before the region is chosen, nor a model its terms exclude', async () => {
    serve([], false, USES, { ...PROFILE, keyHint: 'WXYZ', eligible: false });
    server.use(http.get('*/api/v1/ai/cloud', () => HttpResponse.json({ region: null, profiles: [{ ...PROFILE, keyHint: 'WXYZ', eligible: false }] }), { once: true }));
    server.use(http.put('*/api/v1/ai/cloud/region', () => HttpResponse.json({ region: 'other', profiles: [] })));
    const { user } = await renderApp('/admin/ai?tab=cloud', { capabilities: adminCapabilities });

    await user.click(await providerButton('Gérer Anthropic'));
    let dialog = await screen.findByRole('dialog', { name: 'Anthropic' });
    expect(dialog).toHaveTextContent('Confirmez d’abord la région du foyer.');
    expect(within(dialog).queryByRole('switch')).not.toBeInTheDocument();
    await user.click(within(dialog).getByRole('button', { name: 'Fermer' }));

    await user.click(screen.getByRole('combobox', { name: 'Région du foyer' }));
    await user.click(await screen.findByRole('option', { name: 'Ailleurs' }));
    await waitFor(() => expect(screen.queryByText('Confirmez d’abord la région du foyer.')).not.toBeInTheDocument());
    await user.click(await providerButton('Gérer Anthropic'));
    dialog = await screen.findByRole('dialog', { name: 'Anthropic' });
    expect(dialog).toHaveTextContent('lui permettent de s’entraîner sur vos données');
    expect(within(dialog).queryByRole('switch')).not.toBeInTheDocument();
  });

  it('says what still keeps an enabled provider from being called', async () => {
    const enabled = { ...PROFILE, keyHint: 'WXYZ', enabled: true };
    serve([], false, USES, enabled);
    server.use(http.get('*/api/v1/ai/budget', () => HttpResponse.json({ ...BUDGET, monthlyBudgetEur: '0.00', status: 'off' })));
    const { user } = await renderApp('/admin/ai?tab=cloud', { capabilities: adminCapabilities });

    expect(await screen.findByText(/aucun plafond n’est fixé : aucun appel payant ne part/)).toBeInTheDocument();
    expect(await screen.findByText(/Anthropic · claude-opus-5-5 est activé, mais aucun usage ne va vers lui/)).toBeInTheDocument();
    await user.click(screen.getByRole('link', { name: 'Choisir dans « Usages »' }));
    expect(await screen.findByRole('tab', { name: 'Usages', selected: true })).toBeInTheDocument();
  });

  it('says nothing is missing once a use goes to the provider, under a ceiling', async () => {
    serve([], false, USES.map((u) => (u.use === 'chat' ? { ...u, mode: 'cloud' } : u)), { ...PROFILE, keyHint: 'WXYZ', enabled: true });
    await renderApp('/admin/ai?tab=cloud', { capabilities: adminCapabilities });

    expect(await screen.findByRole('row', { name: /1 activé sur 1/ })).toBeInTheDocument();
    expect(await screen.findByText(/16,50\s€ dépensés/)).toBeInTheDocument();
    expect(screen.queryByText(/aucun usage ne va vers lui/)).not.toBeInTheDocument();
    expect(screen.queryByText(/aucun appel payant ne part/)).not.toBeInTheDocument();
  });

  it('says when this version ships no provider', async () => {
    serve([], false, USES, []);
    await renderApp('/admin/ai?tab=cloud', { capabilities: adminCapabilities });

    expect(await screen.findByText('Aucun fournisseur n’est disponible dans cette version de Nid.')).toBeInTheDocument();
  });

  it('disables a model after a confirmation', async () => {
    serve([worker()], false, USES, { ...PROFILE, keyHint: 'WXYZ', enabled: true });
    let disabled = 0;
    server.use(http.post('*/api/v1/ai/cloud/profiles/anthropic-claude/disable', () => { disabled++; return HttpResponse.json({ region: 'eea_ch_uk', profiles: [PROFILE] }); }));
    const { user } = await renderApp('/admin/ai?tab=cloud', { capabilities: adminCapabilities });

    await user.click(await providerButton('Gérer Anthropic'));
    await user.click(within(await screen.findByRole('dialog', { name: 'Anthropic' })).getByRole('switch', { name: 'Assistant' }));
    const confirm = await screen.findByRole('alertdialog');
    expect(confirm).toHaveTextContent('Nid n’enverra plus rien à Anthropic');
    expect(disabled).toBe(0);
    await user.click(within(confirm).getByRole('button', { name: 'Confirmer' }));
    await waitFor(() => expect(disabled).toBe(1));
  });

  it('opens on « Usages », on the tab of the URL, and on « Usages » again for an unknown one', async () => {
    serve([worker()]);
    const { user } = await renderApp('/admin/ai?tab=inconnu', { capabilities: adminCapabilities });
    expect(await screen.findByRole('tab', { name: 'Usages', selected: true })).toBeInTheDocument();
    await user.click(screen.getByRole('tab', { name: 'Workers' }));
    expect(await screen.findByRole('row', { name: /Serveur du salon/ })).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Ajouter un worker' })).toBeInTheDocument();
  });

  it('enables a profile on its current terms after a confirmation, and offers the cloud to the uses', async () => {
    serve([worker()], false, USES, { ...PROFILE, keyHint: 'WXYZ' });
    const sent: unknown[] = [];
    server.use(http.post('*/api/v1/ai/cloud/profiles/anthropic-claude/enable', async ({ request }) => {
      sent.push(await request.json());
      serve([worker()], false, USES, { ...PROFILE, keyHint: 'WXYZ', enabled: true });
      return HttpResponse.json({ region: 'eea_ch_uk', profiles: [{ ...PROFILE, keyHint: 'WXYZ', enabled: true }] });
    }));
    const { user } = await renderApp('/admin/ai?tab=cloud', { capabilities: adminCapabilities });

    await user.click(await providerButton('Gérer Anthropic'));
    const dialog = await screen.findByRole('dialog', { name: 'Anthropic' });
    await user.click(within(dialog).getByRole('switch', { name: 'Assistant' }));
    const confirm = await screen.findByRole('alertdialog');
    expect(confirm).toHaveTextContent('Chaque adulte en sera prévenu.');
    await user.click(within(confirm).getByRole('button', { name: 'Confirmer' }));

    await waitFor(() => expect(sent).toEqual([{ termsReviewedOn: '2026-11-22' }]));
    await waitFor(() => expect(within(dialog).getByRole('switch', { name: 'Assistant' })).toBeChecked());
    await user.click(within(dialog).getByRole('button', { name: 'Fermer' }));
    await user.click(await screen.findByRole('tab', { name: 'Usages' }));
    const assistant = (await screen.findByRole('heading', { name: 'Assistant' })).parentElement!;
    await user.click(within(assistant).getByRole('combobox', { name: 'Réglage' }));
    expect(await screen.findByRole('option', { name: 'Workers du foyer, puis le cloud' })).toBeInTheDocument();
    await user.keyboard('{Escape}');

    // A chat profile does not embed (#556): no cloud for the search.
    const search = screen.getByRole('heading', { name: 'Recherche par le sens' }).parentElement!;
    await user.click(within(search).getByRole('combobox', { name: 'Réglage' }));
    expect(await screen.findByRole('option', { name: 'Workers du foyer' })).toBeInTheDocument();
    expect(screen.queryByRole('option', { name: 'Workers du foyer, puis le cloud' })).not.toBeInTheDocument();
  });

  it('sends the chat straight to the cloud, on the provider\'s own model, once a chat profile is enabled (#819)', async () => {
    const embed = { ...PROFILE, id: 'openai-embed', provider: 'openai', model: 'text-embedding-3-small', enabled: true, keyHint: 'WXYZ', capabilities: ['embed'] };
    serve([], false, USES, [{ ...PROFILE, enabled: true, keyHint: 'WXYZ' }, embed]);
    const sent: unknown[] = [];
    server.use(http.put('*/api/v1/ai/settings/uses/chat', async ({ request }) => {
      sent.push(await request.json());
      const uses = USES.map((u) => (u.use === 'chat' ? { ...u, mode: 'cloud' } : u));
      serve([], false, uses, [{ ...PROFILE, enabled: true, keyHint: 'WXYZ' }, embed]);
      return HttpResponse.json({ remoteWorkersAllowed: false, uses, allowedKinds: [] });
    }));
    const { user } = await renderApp('/admin/ai', { capabilities: adminCapabilities });

    // Only the chat may: the search keeps one model for its whole index.
    const search = (await screen.findByRole('heading', { name: 'Recherche par le sens' })).parentElement!;
    await user.click(within(search).getByRole('combobox', { name: 'Réglage' }));
    expect(await screen.findByRole('option', { name: 'Workers du foyer, puis le cloud' })).toBeInTheDocument();
    expect(screen.queryByRole('option', { name: 'Cloud uniquement' })).not.toBeInTheDocument();
    await user.keyboard('{Escape}');

    const assistant = screen.getByRole('heading', { name: 'Assistant' }).parentElement!;
    await user.click(within(assistant).getByRole('combobox', { name: 'Réglage' }));
    await user.click(await screen.findByRole('option', { name: 'Cloud uniquement' }));

    await waitFor(() => expect(sent).toEqual([{ mode: 'cloud' }]));
    await waitFor(() => expect(within(assistant).getByRole('textbox', { name: 'Modèle' })).toHaveValue('Celui du fournisseur'));
    expect(within(assistant).queryByRole('combobox', { name: 'Modèle' })).not.toBeInTheDocument();
  });

  it('offers an enabled embed profile as the model of the search, the only one of its index (#556)', async () => {
    const embed = { ...PROFILE, id: 'openai-embed', provider: 'openai', model: 'text-embedding-3-small', enabled: true, keyHint: 'WXYZ', capabilities: ['embed'] };
    serve([worker()], false, USES, [PROFILE, embed]);
    const sent: unknown[] = [];
    server.use(http.put('*/api/v1/ai/settings/uses/embed/model', async ({ request }) => {
      sent.push(await request.json());
      return HttpResponse.json({ remoteWorkersAllowed: false, uses: USES, allowedKinds: [] });
    }));
    const { user } = await renderApp('/admin/ai', { capabilities: adminCapabilities });

    const search = (await screen.findByRole('heading', { name: 'Recherche par le sens' })).parentElement!;
    await user.click(within(search).getByRole('combobox', { name: 'Réglage' }));
    expect(await screen.findByRole('option', { name: 'Workers du foyer, puis le cloud' })).toBeInTheDocument();
    await user.keyboard('{Escape}');
    await user.click(within(search).getByRole('combobox', { name: 'Modèle' }));
    await user.click(await screen.findByRole('option', { name: 'text-embedding-3-small (OpenAI, cloud)' }));

    await waitFor(() => expect(sent).toEqual([{ model: 'text-embedding-3-small' }]));
    // The chat's cloud runs on its own profile's model: no embed model offered there.
    const assistant = screen.getByRole('heading', { name: 'Assistant' }).parentElement!;
    await user.click(within(assistant).getByRole('combobox', { name: 'Modèle' }));
    expect(screen.queryByRole('option', { name: /text-embedding-3-small/ })).not.toBeInTheDocument();
  });

  it('lets an admin pick the document types a cloud provider may read, none by default and never payslips (#556)', async () => {
    serve([worker()], false, USES, PROFILE, ['invoice']);
    const sent: unknown[] = [];
    server.use(http.put('*/api/v1/ai/settings/allowed-kinds', async ({ request }) => {
      sent.push(await request.json());
      return HttpResponse.json({ remoteWorkersAllowed: false, uses: USES, allowedKinds: ['invoice', 'contract'] });
    }));
    const { user } = await renderApp('/admin/ai?tab=cloud', { capabilities: adminCapabilities });

    const section = (await screen.findByRole('heading', { name: 'Données envoyées au cloud' })).closest('section')!;
    expect(await within(section).findByRole('checkbox', { name: 'Factures' })).toBeChecked();
    expect(within(section).getAllByRole('checkbox').map((c) => c.getAttribute('aria-checked'))).toEqual(['false', 'false', 'true', 'false', 'false']);
    expect(within(section).queryByRole('checkbox', { name: /paie/i })).not.toBeInTheDocument();

    await user.click(within(section).getByRole('checkbox', { name: 'Contrats' }));

    await waitFor(() => expect(sent).toEqual([{ kinds: ['invoice', 'contract'] }]));
  });

  it('lets an admin send the masked bank labels to a cloud decide model, off by default, saying what goes (#812)', async () => {
    serve([worker()]);
    const sent: unknown[] = [];
    server.use(http.put('*/api/v1/ai/settings/allowed-kinds', async ({ request }) => {
      sent.push(await request.json());
      return HttpResponse.json({ remoteWorkersAllowed: false, uses: USES, allowedKinds: ['bank_labels'] });
    }));
    const { user } = await renderApp('/admin/ai?tab=cloud', { capabilities: adminCapabilities });

    const section = (await screen.findByRole('heading', { name: 'Données envoyées au cloud' })).closest('section')!;
    const labels = await within(section).findByRole('checkbox', { name: 'Libellés bancaires' });
    expect(labels).not.toBeChecked();
    await user.hover(within(section).getByRole('button', { name: 'À propos : Libellés bancaires' }));
    expect(await screen.findByRole('tooltip')).toHaveTextContent(/libellé masqué.*noms des catégories du foyer : jamais un montant/);

    await user.click(labels);

    await waitFor(() => expect(sent).toEqual([{ kinds: ['bank_labels'] }]));
  });

  it('offers an enabled decide profile as the model of the suggestions, said to be sent masked labels only (#812)', async () => {
    const jev = {
      ...PROFILE, id: 'jev-choice', provider: 'typesafe', model: 'jev-1.14.0', humanReview: null, retentionDays: null, enabled: true, keyHint: 'WXYZ',
      capabilities: ['decide'],
    };
    let chosen: string | null = null;
    const uses = () => USES.map((u) => (u.use === 'decide' ? { ...u, mode: 'self_hosted_then_cloud', model: chosen } : u));
    serve([worker()], false, uses(), [PROFILE, jev]);
    const sent: unknown[] = [];
    server.use(
      http.get('*/api/v1/ai/settings', () => HttpResponse.json({ remoteWorkersAllowed: false, uses: uses(), allowedKinds: [], conversationRetentionDays: 30 })),
      http.put('*/api/v1/ai/settings/uses/decide/model', async ({ request }) => {
        const body = await request.json() as { model: string | null };
        sent.push(body);
        chosen = body.model;
        return HttpResponse.json({ remoteWorkersAllowed: false, uses: uses(), allowedKinds: [] });
      }),
    );
    const { user } = await renderApp('/admin/ai', { capabilities: adminCapabilities });

    const decide = (await screen.findByRole('heading', { name: 'Suggestions de catégories' })).parentElement!;
    expect(decide).toHaveTextContent(/si « Libellés bancaires » est coché dans l’onglet « Fournisseurs cloud »/);
    await user.click(within(decide).getByRole('combobox', { name: 'Modèle' }));
    await user.click(await screen.findByRole('option', { name: 'jev-1.14.0 (TypeSafe AI (Jev), cloud)' }));
    await waitFor(() => expect(sent).toEqual([{ model: 'jev-1.14.0' }]));
    await waitFor(() => expect(decide).toHaveTextContent(/reçoit les libellés masqués et les noms des catégories/));

    // Its terms do not say whether a person may read a request: said so, not guessed.
    await user.click(screen.getByRole('tab', { name: 'Fournisseurs cloud' }));
    await user.click(await providerButton('Gérer TypeSafe AI (Jev)'));
    const cloud = await screen.findByRole('dialog', { name: 'TypeSafe AI (Jev)' });
    expect(cloud).toHaveTextContent('Ses conditions ne disent pas si une personne peut relire une demande');
    expect(cloud).toHaveTextContent(/Hébergé aux États-Unis seulement/);
  });

  it('shows what a provider may do with the data', async () => {
    serve([worker()]);
    const { user } = await renderApp('/admin/ai?tab=cloud', { capabilities: adminCapabilities });

    await user.click(await providerButton('Configurer Anthropic'));
    const section = await screen.findByRole('dialog', { name: 'Anthropic' });
    expect(await within(section).findByText("N’entraîne pas ses modèles sur vos données")).toBeInTheDocument();
    expect(section).toHaveTextContent('Demandes conservées 30 jours chez le fournisseur');
  });

  it("shows the month's spend as the server counts it, and its alert", async () => {
    serve([worker()]);
    await renderApp('/admin/ai?tab=cloud', { capabilities: adminCapabilities });

    const section = (await screen.findByRole('heading', { name: 'Budget du cloud' })).closest('section')!;
    expect(await within(section).findByText(/16,50\s€ dépensés sur 20,00\s€ ; il reste 3,10\s€/)).toBeInTheDocument();
    expect(within(section).getByRole('status')).toHaveTextContent('80 % du budget du mois est dépensé.');
  });

  it('sets the ceiling, sent as the decimal typed', async () => {
    serve([worker()]);
    const sent: unknown[] = [];
    server.use(http.put('*/api/v1/ai/budget', async ({ request }) => {
      sent.push(await request.json());
      return HttpResponse.json({ ...BUDGET, monthlyBudgetEur: '30.00', status: 'ok' });
    }));
    const { user } = await renderApp('/admin/ai?tab=cloud', { capabilities: adminCapabilities });

    const field = await screen.findByLabelText('Plafond mensuel (€)');
    await user.clear(field);
    await user.type(field, '30,00');
    await user.click(within(field.closest('form')!).getByRole('button', { name: 'Enregistrer' }));

    await waitFor(() => expect(sent).toEqual([{ monthlyBudgetEur: '30.00' }]));
    await waitFor(() => expect(toasts()).toHaveTextContent('Budget enregistré.'));
  });

  it("rotates Nid's key and says what each worker needs", async () => {
    serve([worker(), worker({ id: 'w2', name: 'Box' })]);
    server.use(http.post('*/api/v1/ai/key/rotate', () => HttpResponse.json({ fingerprint: ROTATED, unreached: ['w2'] })));
    const { user } = await renderApp('/admin/ai?tab=settings', { capabilities: adminCapabilities });

    await user.click(await screen.findByRole('button', { name: 'Faire tourner la clé de Nid' }));
    await user.click(within(await screen.findByRole('alertdialog')).getByRole('button', { name: 'Confirmer' }));

    const done = await screen.findByRole('dialog', { name: 'Nouvelle clé de Nid' });
    expect(done).toHaveTextContent(`confirm-rotation ${'ef56'.repeat(16)}`);
    expect(done).toHaveTextContent(/n’a pas pu prévenir.*Box/);
  });

  describe('« Suggestions de catégories »: the model, its calibration and what it is sent (#450)', () => {
    const DECIDE_USES = USES.map((u) => (u.use === 'embed' ? { ...u, model: 'bge-m3:latest' } : u.use === 'decide' ? { ...u, model: 'qwen-small' } : u));
    const figures = { threshold: 0.62, shown: 160, correct: 155, wrong: 5, dontKnow: 252, wrongLow: 0.0134, wrongHigh: 0.0711, coverage: 0.388 };
    const profile = (over: Record<string, unknown> = {}) => ({
      evalVersion: 1, options: 38, threshold: 0.62, coldThreshold: null, cases: 412, neighbours: null, withHistory: null, cold: null,
      measuredAt: '2026-11-27T10:00:00+00:00', temperature: 1.2, scoreless: false, guess: figures, reliability: [], ...over,
    });
    const setup = (over: Record<string, unknown> = {}) => ({
      implementation: 'llm-choice', version: '1', model: 'qwen-small', digest: 'sha256:abc', unavailable: null, latest: null, profile: null, ...over,
    });
    const decideRow = async () => (await screen.findByRole('heading', { name: 'Suggestions de catégories' })).parentElement!;

    function serveDecide(views: object[]) {
      serve([worker()], false, DECIDE_USES);
      let read = 0;
      const posted: unknown[] = [];
      server.use(
        http.get('*/api/v1/ai/models', () => HttpResponse.json({ models: [{ name: 'qwen-small', capability: 'decide', workers: 1 }] })),
        // Each read gives the next view, the last one again once they are all read.
        http.get('*/api/v1/banking/category-suggestions/calibrations', () => HttpResponse.json(views[Math.min(read++, views.length - 1)])),
        http.post('*/api/v1/banking/category-suggestions/calibrations', () => {
          posted.push('calibrate');
          return HttpResponse.json({ id: 'c1', status: 'queued', code: null, queuedAt: '2026-11-27T10:00:00+00:00', finishedAt: null }, { status: 202 });
        }),
      );
      return posted;
    }

    it('says plainly that a model never calibrated suggests nothing, calibrates it and follows the run to its figures', async () => {
      const queued = { id: 'c1', status: 'queued', code: null, queuedAt: '2026-11-27T10:00:00+00:00', finishedAt: null };
      const posted = serveDecide([setup(), setup({ latest: queued }), setup({ latest: { ...queued, status: 'done', finishedAt: '2026-11-27T10:01:00+00:00' }, profile: profile() })]);
      const { user, container } = await renderApp('/admin/ai', { capabilities: adminCapabilities });

      const decide = await decideRow();
      expect(await within(decide).findByText('Deviné par IA, avec qwen-small.')).toBeInTheDocument();
      expect(within(decide).getByText('Pas encore calibré : aucune suggestion par IA.')).toBeInTheDocument();
      expect(decide).not.toHaveTextContent(/Libellés bancaires/); // no cloud decide profile enabled: nothing said of one
      await expectNoAxeViolations(container);
      await user.click(within(decide).getByRole('button', { name: 'Calibrer' }));

      await waitFor(() => expect(posted).toEqual(['calibrate']));
      await waitFor(() => expect(toasts()).toHaveTextContent('Calibrage demandé'));
      expect(await within(decide).findByText('Calibrage en attente…')).toBeInTheDocument();
      expect(within(decide).getByRole('button', { name: 'Calibrer' })).toBeDisabled();
      // Read again while it waits, until it is done.
      expect(await within(decide).findByText(/^Calibré le/)).toBeInTheDocument();
      expect(within(decide).getByText('Sur 412 libellés d’essai : 155 justes, 5 faux, 252 « je ne sais pas ».')).toBeInTheDocument();
      expect(within(decide).getByText('Erreurs : entre 1,3 % et 7,1 % des suggestions faites.')).toBeInTheDocument();
      expect(within(decide).getByText('Suggestions faites : 38,8 % des libellés.')).toBeInTheDocument();
      expect(within(decide).getByText('Proposé quand le modèle s’en dit sûr à 62 % au moins.')).toBeInTheDocument();
      expect(within(decide).getByRole('button', { name: 'Calibrer' })).toBeEnabled();
    });

    it('flags a model without scores, and says why a failed run failed', async () => {
      serveDecide([setup({
        latest: { id: 'c2', status: 'failed', code: 'ai.model_unavailable', queuedAt: '2026-11-27T10:00:00+00:00', finishedAt: '2026-11-27T10:00:30+00:00' },
        profile: profile({ threshold: null, scoreless: true }),
      })]);
      const { user } = await renderApp('/admin/ai', { capabilities: adminCapabilities });

      const decide = await decideRow();
      expect(await within(decide).findByText('Le dernier calibrage a échoué : Aucun worker actif ne propose le modèle choisi.')).toBeInTheDocument();
      expect(within(decide).getByText('sans scores')).toBeInTheDocument();
      expect(within(decide).queryByText(/Proposé quand/)).not.toBeInTheDocument();
      await user.hover(within(decide).getByRole('button', { name: 'À propos : sans scores' }));
      expect(await screen.findByRole('tooltip')).toHaveTextContent(/ne dit pas à quel point il est sûr/);
    });

    it('shows by meaning, with history and on the names alone, one of them not offered', async () => {
      serve([worker()], false, USES.map((u) => (u.use === 'embed' ? { ...u, model: 'bge-m3:latest' } : u)));
      server.use(http.get('*/api/v1/banking/category-suggestions/calibrations', () => HttpResponse.json(setup({
        implementation: 'nearest-neighbours', model: 'bge-m3:latest',
        profile: profile({ guess: null, temperature: null, threshold: 0.81, neighbours: 5, withHistory: { ...figures, threshold: 0.81 }, cold: null }),
      }))));
      await renderApp('/admin/ai', { capabilities: adminCapabilities });

      const decide = await decideRow();
      expect(await within(decide).findByText('Par le sens, avec bge-m3:latest (le modèle de la recherche par le sens).')).toBeInTheDocument();
      expect(within(decide).getByText('Avec les opérations déjà classées par le foyer')).toBeInTheDocument();
      expect(within(decide).getByText('Proposé à partir d’une ressemblance de 81 %.')).toBeInTheDocument();
      expect(within(decide).getByText('Avec les seuls noms des catégories')).toBeInTheDocument();
      expect(within(decide).getByText('Pas assez fiable sur les libellés d’essai : rien n’est proposé ainsi.')).toBeInTheDocument();
      expect(within(decide).queryByRole('button', { name: 'Voir ce qui est envoyé au modèle' })).not.toBeInTheDocument();
    });

    it("offers the workers' decide model or by meaning, and shows what the model is sent once unfolded", async () => {
      serveDecide([setup()]);
      const sent: unknown[] = [];
      let sampled = 0;
      server.use(
        http.put('*/api/v1/ai/settings/uses/decide/model', async ({ request }) => {
          sent.push(await request.json());
          return HttpResponse.json({ remoteWorkersAllowed: false, uses: DECIDE_USES });
        }),
        http.get('*/api/v1/banking/category-suggestions/sample', () => {
          sampled++;
          return HttpResponse.json({ texts: ['Sens : débit\nMotif : PHARMACIE DU PORT\nLibellé : CB PHARMACIE DU PORT [N]'] });
        }),
      );
      const { user } = await renderApp('/admin/ai', { capabilities: adminCapabilities });

      const decide = await decideRow();
      expect(sampled).toBe(0);
      await user.click(await within(decide).findByRole('button', { name: 'Voir ce qui est envoyé au modèle' }));
      expect(await within(decide).findByText(/Motif : PHARMACIE DU PORT/)).toBeInTheDocument();
      expect(sampled).toBe(1);

      await user.click(within(decide).getByRole('combobox', { name: 'Modèle' }));
      await user.click(await screen.findByRole('option', { name: 'Par le sens (bge-m3:latest, celui de la recherche par le sens)' }));
      await waitFor(() => expect(sent).toEqual([{ model: null }]));
    });
  });
});
