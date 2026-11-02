import { HubConnectionBuilder, LogLevel } from '@microsoft/signalr';

export interface TopupRequestedEvent {
  topupId: string;
  customerId: string;
  customerName?: string;
  computerCode?: string;
  amount: number;
  paymentMethod?: 'Cash' | 'Transfer' | string;
  note?: string;
  createdAt?: string;
}

type TopupListener = (event: TopupRequestedEvent) => void;
const topupListeners = new Set<TopupListener>();

export function subscribeTopupRequested(listener: TopupListener) {
  topupListeners.add(listener);
  return () => {
    topupListeners.delete(listener);
  };
}

export function connectRealtime(token: string, refresh: () => void) {
  const url = import.meta.env.VITE_SIGNALR_URL || (import.meta.env.PROD ? '/hubs/internetcafe' : '');
  if (!url) return () => {};
  const connection = new HubConnectionBuilder()
    .withUrl(url, { accessTokenFactory: () => token })
    .withAutomaticReconnect([0, 2000, 10000, 30000])
    .configureLogging(LogLevel.Warning)
    .build();

  for (const event of ['ComputerChanged', 'SessionStarted', 'SessionEnded', 'BalanceChanged', 'TopupDecided', 'OrderCreated', 'OrderChanged']) {
    connection.on(event, refresh);
  }

  connection.on('TopupRequested', (payload: any) => {
    refresh();
    const data = payload?.data || payload;
    if (data && (data.topupId || data.amount)) {
      topupListeners.forEach(listener => {
        try {
          listener(data as TopupRequestedEvent);
        } catch (err) {
          console.error('Error handling TopupRequested event:', err);
        }
      });
    }
  });

  connection.onreconnected(refresh);
  void connection.start().then(refresh).catch(() => { /* HTTP polling remains active until hub is configured. */ });
  return () => { void connection.stop(); };
}
