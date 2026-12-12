// Generates ground truth for npm glob 13.0.5 (opencode v1.19.4 instructions expansion). Usage: node glob13-gen.mjs <out.json> [scratchRoot]
import fs from 'node:fs'; import path from 'node:path'; import os from 'node:os';
import { glob } from 'glob';
const out = process.argv[2]; if (!out) throw new Error('usage: node glob13-gen.mjs <out.json> [root]');
const root = process.argv[3] ?? fs.mkdtempSync(path.join(os.tmpdir(), 'glob13-'));
fs.rmSync(root, { recursive: true, force: true }); fs.mkdirSync(root, { recursive: true });
const files = ['common/dir/a.md','common/dir/sub/b.md','target/a.md','target/sub/b.md','pkg/real/a.md','deep/x.md','real.md','top.md','real/own.md'];
for (const f of files) { fs.mkdirSync(path.join(root, path.dirname(f)), { recursive: true }); fs.writeFileSync(path.join(root, f), '# ' + f + '\n'); }
fs.mkdirSync(path.join(root, 'innerdir'), { recursive: true });
const links = { 'shared':'common/dir','pkg/shared':'../common/dir','real/lnk':'../target','pkg/lnk':'../target',
  'outer':'innerdir','innerdir/in':'../deep','gone':'nowhere','file.md':'real.md','loop':'.' };
for (const [l, t] of Object.entries(links)) fs.symlinkSync(t, path.join(root, l));
const layout = [];
(function walk(rel) { // lstat walk, never follows links
  for (const n of fs.readdirSync(path.join(root, rel)).sort()) {
    const p = rel ? rel + '/' + n : n; const st = fs.lstatSync(path.join(root, p));
    if (st.isSymbolicLink()) layout.push({ path: p, kind: 'link', target: fs.readlinkSync(path.join(root, p)) });
    else if (st.isDirectory()) { layout.push({ path: p, kind: 'dir', target: null }); walk(p); }
    else layout.push({ path: p, kind: 'file', target: null });
  }
})('');
const sort = a => [...a].sort((x, y) => (x < y ? -1 : x > y ? 1 : 0));
const patterns = ['shared/**/*.md','shared/*.md','pkg/shared/**/*.md','real/**/*.md','pkg/**/*.md','**/*.md','**/a.md',
  '*/a.md','sh?red/a.md','pkg/*/a.md','outer/in/*.md','outer/**/*.md','**/x.md','gone/*.md','gone/**','*.md','loop/**/*.md',
  'shared/**','real/**','outer/**','**','gone','file.md','./shared/*.md','{shared,target}/a.md','*/*/a.md','**/sub/*.md',
  'pkg/**/sub/*.md','shared/**/b.md','loop/**/in/*.md','loop/*/a.md','loop/loop/**/*.md','pkg/**/**/*.md','**/**/*.md','loop/**/*/a.md'];
const options = { absolute: false, dot: true, follow: false, nodir: true };
const cases = [];
for (const pattern of patterns) {
  const r = await Promise.race([glob(pattern, { cwd: root, ...options }), new Promise(res => setTimeout(() => res('TIMEOUT'), 20000))]);
  cases.push(r === 'TIMEOUT' ? { pattern, matches: null, note: 'did not terminate in 20s' } : { pattern, matches: sort(r) });
}
const doc = { glob: '13.0.5', node: process.version, options, layout, cases };
fs.mkdirSync(path.dirname(out), { recursive: true });
fs.writeFileSync(out, JSON.stringify(doc, null, 2) + '\n');
for (const c of cases) console.log(c.pattern, '->', JSON.stringify(c.matches));
process.exit(0);
