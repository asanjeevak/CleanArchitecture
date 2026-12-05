export interface PricedQuantity {
  unitPrice: number;
  quantity: number;
}

export function calculateTotal(items: readonly PricedQuantity[]): number {
  const cents = items.reduce((total, item) => total + Math.round(item.unitPrice * 100) * item.quantity, 0);
  return cents / 100;
}

export function formatCurrency(amount: number): string {
  return new Intl.NumberFormat(undefined, { style: "currency", currency: "USD" }).format(amount);
}