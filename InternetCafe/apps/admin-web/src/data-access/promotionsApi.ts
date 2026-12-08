import { api } from './api';

export type Scope = 'Topup' | 'Food';
export type Promotion = {
  id: number; code: string; name: string; scope: Scope | 'Category' | 'Product'; percent: number;
  targetIds: string[]; createdAt: string; stoppedAt: string | null;
};
export type PromotionResponse = Omit<Promotion, 'code'> & { code?: string | null };

type PromotionPayload = { name: string; scope: Scope; percent: number; targetIds: string[] };

export const listPromotionRows = () => api<PromotionResponse[]>('/promotions');
export const writePromotion = (payload: PromotionPayload, id?: number) =>
  api<{ id: number }>(id === undefined ? '/promotions' : '/promotions/' + id, id === undefined ? 'POST' : 'PATCH', payload);
export const stopPromotion = (id: number) => api('/promotions/' + id + '/stop', 'POST');
