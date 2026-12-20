// Runs the tests inside the Firebase emulator, with the web app's real rules. Needs Node, the Firebase CLI and Java 21+.
//   firebase emulators:exec --only auth,firestore --project apollohr-9b84f "node <this file>"   (from the web app)
// FirebaseClient takes one address standing in for all of Firebase, so this puts one in front of the two emulators.
import http from 'node:http';
import {spawn} from 'node:child_process';
import {dirname} from 'node:path';
import {fileURLToPath} from 'node:url';

const route = url => url.startsWith('/v1/accounts') ? [9099, '/identitytoolkit.googleapis.com' + url]
  : url.startsWith('/v1/token') ? [9099, '/securetoken.googleapis.com' + url] : [8080, url];
const server = http.createServer((req, res) => {
  const [port, path] = route(req.url);
  const up = http.request({host: '127.0.0.1', port, path, method: req.method, headers: req.headers}, r => {
    res.writeHead(r.statusCode, {...r.headers, date: new Date().toUTCString()});
    r.pipe(res);
  });
  up.on('error', () => res.writeHead(502).end());
  req.pipe(up);
});
server.listen(0, '127.0.0.1', () => {
  const env = {...process.env, APOLLO_TEST_SERVER: `http://127.0.0.1:${server.address().port}`};
  const t = spawn('dotnet', ['test', '--nologo', ...process.argv.slice(2)], {cwd: dirname(fileURLToPath(import.meta.url)), stdio: 'inherit', env});
  t.on('exit', code => { server.close(); process.exit(code ?? 1); });
});
