import { createServer } from 'node:http';

const sessions = new Map();
const subscriptions = new Map();
const invoices = new Map();
let failInvoice = false;

createServer(async (request, response) => {
  const { method, url } = request;
  const reply = (value, status = 200) =>
    response.writeHead(status, { 'content-type': 'application/json' }).end(JSON.stringify(value));
  let body = '';
  for await (const bytes of request) body += bytes;
  if (url === '/control' && method === 'POST') {
    const { sessionId, status, invoiceId, paidThrough, failNextInvoice, endSession } = JSON.parse(body);
    const session = sessions.get(sessionId);
    if (!session) return reply({}, 404);
    if (endSession) session.status = 'expired';
    if (status) {
      session.status = 'complete';
      session.subscription = 'sub_' + sessionId.slice('cs_test_'.length);
      const existing = subscriptions.get(session.subscription);
      subscriptions.set(session.subscription, {
        id: session.subscription, livemode: false, status, metadata: session.subscriptionMetadata,
        customer: 'cus_fixture', cancel_at_period_end: existing?.cancel_at_period_end ?? false,
      });
    }
    if (invoiceId) invoices.set(invoiceId, {
      id: invoiceId, livemode: false, subscription: session.subscription,
      status: paidThrough ? 'paid' : 'open',
      lines: { data: paidThrough ? [{ type: 'subscription', proration: false,
        price: { id: 'price_fixture' }, period: { end: paidThrough } }] : [] },
    });
    failInvoice = !!failNextInvoice;
    return reply({ subscription: session.subscription });
  }
  if (request.headers.authorization !== 'Bearer ' + ['sk', 'test', 'fixture'].join('_')) return reply({}, 401);
  if (url === '/v1/checkout/sessions' && method === 'POST') {
    const parameters = new URLSearchParams(body);
    const account = parameters.get('subscription_data[metadata][account_id]');
    const attempt = parameters.get('subscription_data[metadata][checkout_attempt]');
    if (parameters.get('mode') !== 'subscription' || parameters.get('line_items[0][price]') !== 'price_fixture' ||
        parameters.get('payment_method_types[0]') !== 'card' || !account || !attempt ||
        parameters.get('client_reference_id') !== account ||
        parameters.get('success_url') !== 'http://localhost:8080/account/subscription?checkout=success' ||
        parameters.get('cancel_url') !== 'http://localhost:8080/account/subscription?checkout=cancelled') return reply({}, 400);
    const id = `cs_test_fixture${sessions.size + 1}`;
    const session = { id, livemode: false, status: 'open', url: `https://checkout.stripe.com/c/pay/${id}`,
      subscriptionMetadata: { account_id: account, checkout_attempt: attempt } };
    sessions.set(id, session);
    return reply(session);
  }
  const [, , collection, id, action] = url.split('/');
  const value = (collection === 'subscriptions' ? subscriptions : collection === 'invoices' ? invoices : sessions)
    .get(collection === 'checkout' ? action : id);
  if (!value) return reply({}, 404);
  if (collection === 'invoices' && failInvoice) {
    failInvoice = false;
    return reply({}, 503);
  }
  if (method === 'DELETE' && collection === 'subscriptions') value.status = 'canceled';
  if (method === 'POST' && collection === 'subscriptions') {
    if (new URLSearchParams(body).get('cancel_at_period_end') !== 'true') return reply({}, 400);
    value.cancel_at_period_end = true;
  }
  if (method === 'POST' && collection === 'checkout' && url.endsWith('/expire')) value.status = 'expired';
  reply(value);
}).listen(8080, '0.0.0.0');
