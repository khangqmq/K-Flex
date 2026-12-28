import { createServer } from 'node:http';

let throttled = false;
createServer((request, response) => {
  const [, run, endpoint, id] = new URL(request.url, 'http://fixture').pathname.split('/');
  const send = (status, data, headers) => {
    console.log(JSON.stringify({ run, endpoint, id, status, time: Date.now() }));
    response.writeHead(status, { 'content-type': 'application/json', ...headers });
    response.end(JSON.stringify(data));
  };
  if (request.headers.authorization !== 'Bearer fixture') {
    send(401, {});
  } else if (run === 'first' && id === 'popular' && !throttled) {
    throttled = true;
    send(429, {}, { 'retry-after': '1' });
  } else if (run === 'malformed' && id === 'popular') {
    send(200, { results: [null] });
  } else if (run === 'down' || run === 'blocked' || run === 'probe-fails') {
    send(503, {});
  } else if (endpoint === 'movie' && id === 'popular') {
    send(200, { results: (run === 'failure' ? [22, 11] : [11, 22]).map(id => ({ id })) });
  } else if (run === 'failure' && id === '11') {
    send(503, {});
  } else {
    send(200, {
      id: Number(id), title: `<b>Fixture ${id}</b>`,
      overview: run === 'failure' ? 'Do not publish this.' : '&lt;b&gt;Plain overview&lt;/b&gt;',
      release_date: '2024-03-05', vote_average: 7.5, poster_path: '/Poster01.jpg',
      backdrop_path: '/Backdrop01.jpg', genres: [{ name: 'Science Fiction' }],
      production_countries: [{ iso_3166_1: 'VN', name: 'Vietnam' }],
      videos: { results: [{ site: 'YouTube', type: 'Trailer', key: 'abcdefghijk' }] },
    });
  }
}).listen(8080, '0.0.0.0');
