// Screen 1: the shop's order page with the support chat in the corner.
import { ProductIcon } from './ProductIcon';
import { WindowFrame } from '../components/WindowFrame';
import { customerFor } from '../personas';
import { formatMoney } from '../lib/format';
import { isEmail, useOrder, useSandboxCtx } from '../state/context';
import { ChatWidget, type Autoplay } from './ChatWidget';

export function ShopWindow({
  orderId,
  autoplay,
  onSent,
  focusComplaintId,
}: {
  orderId: number;
  autoplay?: Autoplay | null;
  onSent?: (id: string) => void;
  focusComplaintId?: string | null;
}) {
  const persona = customerFor(orderId);
  const { data } = useSandboxCtx();
  const { detail, live } = useOrder(orderId);
  const refunded = live?.refunded ?? detail?.refunded ?? 0;
  const status = live?.status ?? detail?.status ?? '';
  const inbox = data.feed.filter(isEmail).filter((e) => e.name === persona.name || e.orderId === orderId);
  const orderedOn = detail?.orderedOn ?? live?.orderedOn;
  const ordered = orderedOn ? new Date(orderedOn.slice(0, 10) + 'T12:00:00').toLocaleDateString('en-US', { month: 'short', day: 'numeric' }) : '';

  return (
    <div className="shop-and-inbox">
    <WindowFrame persona={persona} app="Northwind Supply — shop" className="win-shop" yourApp>
      <div className="shop">
        <div className="shop-page" data-part="app">
          <nav className="shop-nav" aria-label="Shop">
            <span className="shop-logo">NORTHWIND SUPPLY</span>
            <span className="shop-links" aria-hidden="true">
              <span>Shop</span>
              <span>Tableware</span>
              <span>Glass</span>
              <span>Account</span>
              <span>🛒</span>
            </span>
          </nav>
          <h2 className="shop-h">
            Your order {orderId}
            {ordered && <span className="shop-sub"> · ordered {ordered}</span>}
          </h2>
          {detail ? (
            <table className="lines">
              <caption className="vh">Order lines</caption>
              <tbody>
                {detail.lines.map((l) => (
                  <tr key={l.product}>
                    <td className="thumb" aria-hidden="true">
                      <ProductIcon product={l.product} />
                    </td>
                    <th scope="row">
                      {l.product}
                      {l.quantity > 1 && <span className="qty"> ×{l.quantity}</span>}
                    </th>
                    <td className="amt">{formatMoney(l.amount)}</td>
                  </tr>
                ))}
              </tbody>
              <tfoot>
                <tr>
                  <td />
                  <th scope="row">Total</th>
                  <td className="amt">{formatMoney(detail.total)}</td>
                </tr>
                {refunded > 0 && (
                  <tr className="refunded-row" key={refunded}>
                    <td />
                    <th scope="row">Refunded</th>
                    <td className="amt">
                      {formatMoney(refunded)} <span aria-hidden="true">✓</span>
                    </td>
                  </tr>
                )}
              </tfoot>
            </table>
          ) : (
            <div className="skeleton" aria-busy="true" />
          )}
          <p className="shop-status">
            Status: <b data-testid="order-status">{status}</b>
          </p>
        </div>
        <ChatWidget orderId={orderId} autoplay={autoplay} onSent={onSent} focusComplaintId={focusComplaintId} />
      </div>
    </WindowFrame>
    {inbox.length > 0 && (
      // The customer's own mailbox: a separate window, not part of the shop's page.
      <WindowFrame persona={persona} app={`${persona.first}'s email`} className="win-inbox">
        <section className="inbox" aria-label="Inbox">
          <h3>✉ Inbox</h3>
          <ul>
            {inbox.map((e) => (
              <li key={e.id}>
                <b>Northwind Supply</b> — {e.subject}
                <div className="inbox-body">“{e.body}”</div>
              </li>
            ))}
          </ul>
        </section>
      </WindowFrame>
    )}
    </div>
  );
}
