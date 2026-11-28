// Build steps for the mod. M0: copy the shared probe targets next to protocol.js.
// M7: the esbuild renderer bundle (dist/renderer.js) and its stylesheet (dist/renderer.css).
import { copyFileSync, mkdirSync } from 'node:fs';
import { dirname, join } from 'node:path';
import { fileURLToPath } from 'node:url';
import esbuild from 'esbuild';

const here = dirname(fileURLToPath(import.meta.url));

copyFileSync(join(here, '..', 'contracts', 'probe-targets.json'), join(here, 'src', 'shared', 'probe-targets.json'));
console.log('copied contracts/probe-targets.json -> src/shared/probe-targets.json');

// ---- M7: renderer bundle ----
const dist = join(here, 'dist');
mkdirSync(dist, { recursive: true });
await esbuild.build({
  entryPoints: [join(here, 'src', 'renderer', 'index.js')],
  outfile: join(dist, 'renderer.js'),
  bundle: true,
  format: 'iife',
  platform: 'browser',
  target: 'chrome120',
  minify: false,
  legalComments: 'none',
  logLevel: 'warning',
});
copyFileSync(join(here, 'src', 'renderer', 'styles.css'), join(dist, 'renderer.css'));
console.log('built dist/renderer.js and dist/renderer.css');
