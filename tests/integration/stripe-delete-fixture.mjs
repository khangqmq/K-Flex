import { createServer } from 'node:http';

let canceled = false;
createServer((request, response) => {
  console.log(request.method + ' ' + request.url);
  const accepted = request.headers.authorization === 'Bearer ' + ['sk', 'test', 'fixture'].join('_') &&
    request.url === '/v1/subscriptions/sub_fixture';
  response.setHeader('content-type', 'application/json');
  if (!accepted) {
    response.writeHead(404).end('{}');
  } else if (request.method === 'DELETE') {
    canceled = true;
    // The provider committed the cancellation but the acknowledgement was lost.
    response.writeHead(503).end('{}');
  } else {
    response.end(JSON.stringify({ id: 'sub_fixture', status: canceled ? 'canceled' : 'active', livemode: false }));
  }
}).listen(8080, '0.0.0.0');
