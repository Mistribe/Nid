import { screen, waitFor, within } from '@testing-library/react';
import { http, HttpResponse } from 'msw/http';
import { beforeAll, describe, expect, it } from 'vitest';
import type { AccountMerge } from '@/api/banking';
import { expectNoAxeViolations } from '@/test/axe';
import { pick } from '@/test/controls';
import { renderApp } from '@/test/renderApp';
import { server } from '@/test/server';
import { account, CHECKING, connection, serveBanks } from './testData';

const RELEVE = '00000000-0000-7000-8000-0000000000b9';
const releve = account({ id: RELEVE, name: 'Relevé ·5678', ibanMasked: null, synced: false, statementOnly: true, lastBalance: null, lastBalanceOn: null });

const view = (over: Partial<AccountMerge> = {}): AccountMerge => ({ accounts: [], into: null, movedCount: 0, knownCount: 0, probablyKnownCount: 0, written: false, ...over });

/** The bank's « Compte courant », and the « Relevé » account no connection lists; the merge route answers by what it is sent. */
function serve() {
  const sent: { id: string; body: Record<string, unknown> }[] = [];
  serveBanks([connection()], [], [...connection().accounts, releve]);
  server.use(http.post('*/api/v1/banking/accounts/:id/merge', async ({ params, request }) => {
    const body = await request.json() as Record<string, unknown>;
    sent.push({ id: String(params.id), body });
    if (!body.intoAccountId) return HttpResponse.json(view({ accounts: [{ id: CHECKING, name: 'Compte courant', ibanMasked: '1234' }] }));
    return HttpResponse.json(view({ into: CHECKING, movedCount: body.keepProbablyKnown ? 9 : 8, knownCount: 3, probablyKnownCount: 1, written: body.confirm === true }));
  }));
  return sent;
}

describe('merging a statement account', () => {
  beforeAll(async () => { await import('./BanksPage'); }, 30_000);

  it('is offered only on an account fed by statement files alone', async () => {
    serve();
    const { user } = await renderApp('/settings/banks');

    await user.click((await screen.findAllByRole('button', { name: 'Actions sur Relevé ·5678' }))[0]!);
    expect(await screen.findByRole('menuitem', { name: 'Fusionner dans un autre compte' })).toBeInTheDocument();
    await user.keyboard('{Escape}');
    expect(screen.queryByRole('button', { name: 'Actions sur Compte courant' })).toBeNull();
  });

  it('previews what moves into the picked account, then merges, the probable duplicates kept on request', async () => {
    const sent = serve();
    const { user, container } = await renderApp('/settings/banks');

    await user.click((await screen.findAllByRole('button', { name: 'Actions sur Relevé ·5678' }))[0]!);
    await user.click(await screen.findByRole('menuitem', { name: 'Fusionner dans un autre compte' }));
    const dialog = await screen.findByRole('dialog', { name: 'Fusionner Relevé ·5678' });
    expect(within(dialog).getByRole('button', { name: 'Fusionner' })).toBeDisabled();

    await within(dialog).findByRole('combobox', { name: 'Fusionner dans' });
    await pick(user, 'Fusionner dans', 'Compte courant · •••• 1234');
    expect(await within(dialog).findByText('8 opérations déplacées, 3 déjà dans ce compte, 1 probablement déjà connue')).toBeInTheDocument();
    await user.click(within(dialog).getByRole('switch', { name: 'Garder aussi les opérations probablement déjà connues' }));
    await expectNoAxeViolations(container);
    await user.click(within(dialog).getByRole('button', { name: 'Fusionner' }));

    expect(await screen.findByText('Comptes fusionnés : 9 opérations déplacées.')).toBeInTheDocument();
    expect(sent).toEqual([
      { id: RELEVE, body: { intoAccountId: null, confirm: false, keepProbablyKnown: false } },
      { id: RELEVE, body: { intoAccountId: CHECKING, confirm: false, keepProbablyKnown: false } },
      { id: RELEVE, body: { intoAccountId: CHECKING, confirm: true, keepProbablyKnown: true } },
    ]);
  });

  it('says why a merge is refused', async () => {
    serve();
    server.use(http.post('*/api/v1/banking/accounts/:id/merge', () => HttpResponse.json({ status: 422, code: 'banking.merge_envelope' }, { status: 422 })));
    const { user } = await renderApp('/settings/banks');

    await user.click((await screen.findAllByRole('button', { name: 'Actions sur Relevé ·5678' }))[0]!);
    await user.click(await screen.findByRole('menuitem', { name: 'Fusionner dans un autre compte' }));

    await waitFor(() => expect(screen.getByRole('alert')).toHaveTextContent('Détachez d’abord ce compte de son enveloppe, puis fusionnez-le.'));
  });
});
