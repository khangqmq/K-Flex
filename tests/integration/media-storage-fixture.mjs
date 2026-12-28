import { createServer, request as forward } from 'node:http';

let rejectOutput = false;
const attempts = new Set();
createServer((request, response) => {
  if (request.method === 'POST' && request.url === '/reject-output') {
    rejectOutput = true;
    response.end('ok');
    return;
  }

  if (request.method === 'PUT' && request.url.includes('/hls/')) {
    const prefix = request.url.slice(0, request.url.lastIndexOf('/'));
    if (attempts.has(prefix)) {
      request.resume();
      if (rejectOutput) {
        response.writeHead(503, { 'content-type': 'application/xml' });
        response.end('<Error><Code>ServiceUnavailable</Code></Error>');
      }
      return;
    }
    attempts.add(prefix);
  }

  const upstream = forward({
    hostname: 'storage', port: 9000, method: request.method, path: request.url, headers: request.headers,
  }, result => {
    response.writeHead(result.statusCode, result.headers);
    result.pipe(response);
  });
  response.on('close', () => upstream.destroy());
  upstream.on('error', () => {
    if (!response.headersSent) response.writeHead(502);
    response.end();
  });
  request.pipe(upstream);
}).listen(8080, '0.0.0.0');
