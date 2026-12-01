import { QueryClient } from '@tanstack/react-query';
import { describe, expect, it, vi } from 'vitest';
import { invalidateProperties, PROPERTY, PROPERTY_DVF, PROPERTY_RECEIPTS } from '@/api/properties';

describe('invalidateProperties', () => {
  it('drops the receipts with the detail: a flow or a lease changed changes the receipt', async () => {
    const client = new QueryClient();
    const invalidate = vi.spyOn(client, 'invalidateQueries');

    await invalidateProperties(client);

    expect(invalidate).toHaveBeenCalledWith({ queryKey: ['get', PROPERTY] });
    expect(invalidate).toHaveBeenCalledWith({ queryKey: ['get', PROPERTY_RECEIPTS] });
  });

  it('drops the DVF location too: an address edit locates the property again', async () => {
    const client = new QueryClient();
    const invalidate = vi.spyOn(client, 'invalidateQueries');

    await invalidateProperties(client);

    expect(invalidate).toHaveBeenCalledWith({ queryKey: ['get', PROPERTY_DVF] });
  });
});
