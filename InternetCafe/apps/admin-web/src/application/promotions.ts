import { listPromotionRows, writePromotion, type Promotion, type Scope } from '../data-access/promotionsApi';

export type PromotionInput = { name: string; scope: Scope; percent: number; categoryIds: string[]; productIds: string[] };
export async function getPromotions(): Promise<Promotion[]> {
  const rows = await listPromotionRows();
  return rows.map(row => ({ ...row, code: row.code?.trim() || `KM-${String(row.id).padStart(6, '0')}` }));
}

export function savePromotion({ values, id }: { values: PromotionInput; id?: number }) {
  return writePromotion({
    name: values.name,
    scope: values.scope,
    percent: values.percent,
    targetIds: values.scope === 'Topup' ? [] : [...(values.categoryIds ?? []), ...(values.productIds ?? [])],
  }, id);
}
