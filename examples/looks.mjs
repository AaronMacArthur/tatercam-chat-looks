// TaterCam Local API v1. Run with no arguments to list saved Looks.
import { Agent, request } from 'node:http';

const hints = {
  401: 'Check the pairing code before trying again.',
  409: 'TaterCam is busy. Drop this command.',
  429: 'Pause requests and check the pairing code.',
  504: 'Outcome unknown. Check the active Look before another command.',
};

async function send(key, lookId) {
  const applying = lookId !== undefined;
  const headers = { 'X-TaterCam-Key': key };
  const body = applying ? JSON.stringify({ lookId }) : undefined;
  if (applying) {
    headers['Content-Type'] = 'application/json';
    headers['Content-Length'] = Buffer.byteLength(body);
  }

  // A dedicated agent ignores global proxy settings. node:http never follows redirects.
  const response = await new Promise((resolve, reject) => {
    const req = request({
      hostname: '127.0.0.1',
      port: 5179,
      path: applying ? '/api/v1/looks/apply' : '/api/v1/looks',
      method: applying ? 'POST' : 'GET',
      agent: new Agent({ keepAlive: false, proxyEnv: {} }),
      signal: AbortSignal.timeout(applying ? 65_000 : 5_000),
      headers,
    }, resolve);
    req.on('error', reject);
    req.end(body);
  });
  if (response.statusCode !== 200) {
    response.destroy();
    console.error(`HTTP ${response.statusCode}. ${hints[response.statusCode] ?? 'See README.md.'}`);
    process.exitCode = 1;
    return;
  }
  response.setEncoding('utf8');
  let raw = '';
  for await (const chunk of response) raw += chunk;
  const result = JSON.parse(raw);
  if (result?.ok !== true) throw new Error('Unexpected reply.');
  console.log(JSON.stringify(result, null, 2));
}

const args = process.argv.slice(2);
const usage = 'node looks.mjs [--apply LOOK_ID]   List by default or apply one complete saved Look.';
const key = process.env.TATERCAM_KEY?.trim();
if (args.length === 1 && args[0] === '--help') {
  console.log(usage);
} else if (args.length && (args.length !== 2 || args[0] !== '--apply' ||
    !args[1].trim() || args[1].length > 128)) {
  console.error(usage);
  process.exitCode = 2;
} else if (!key || /[^\x20-\x7e]/.test(key)) {
  console.error('Set TATERCAM_KEY to the pairing code from TaterCam Settings.');
  process.exitCode = 2;
} else {
  try {
    await send(key, args[1]);
  } catch {
    // Avoid printing request headers or exception details containing secrets.
    console.error('No valid reply from TaterCam. Check the app and active Look. Do not auto-retry.');
    process.exitCode = 1;
  }
}
