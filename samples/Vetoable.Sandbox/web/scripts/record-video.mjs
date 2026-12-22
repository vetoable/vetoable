// Clean "app-only" cut of the sandbox story: hides the sandbox's own navigation and labels, adds captions.
//   node scripts/record-video.mjs http://127.0.0.1:8080 /path/to/out-dir
import { chromium } from '@playwright/test';
const [base = 'http://127.0.0.1:8080', out = './video'] = process.argv.slice(2);
const size = { width: 1280, height: 720 };
const browser = await chromium.launch();
const ctx = await browser.newContext({ viewport: size, recordVideo: { dir: out, size }, colorScheme: 'light' });
const page = await ctx.newPage();
const pause = (s) => page.waitForTimeout(s * 1000);
const CSS = `
  .frame-top, .frame-bottom, .caption-wrap, [data-testid="tag-app"], [data-testid="tag-vetoable"], .part-tag, .part-note,
  .next-hint, .skip, .part-line { display: none !important; }
  .story { padding-top: 12px !important; }
  #vt-cap { position: fixed; left: 50%; bottom: 22px; transform: translateX(-50%); z-index: 99999; max-width: 1040px;
    background: rgba(11,11,11,.9); color: #fff; font: 600 26px/1.3 Archivo, system-ui, sans-serif; letter-spacing: -.01em;
    padding: 14px 26px; border-radius: 12px; text-align: center; transition: opacity .35s; }
  #vt-cap b { color: #ff6b85; }
  #vt-title { position: fixed; inset: 0; z-index: 100000; background: #0b0b0b; color: #fff; display: flex; flex-direction: column; align-items: center; justify-content: center;
    text-align: center; font: 800 54px/1.1 Archivo, system-ui, sans-serif; letter-spacing: -.02em; transition: opacity .5s; }
  #vt-title small { display: block; margin-top: 22px; font: 500 24px/1.4 Archivo, system-ui, sans-serif; color: #bdbdb8; }
  #vt-title i { color: #e4002b; font-style: normal; }`;
async function prep() { await page.addStyleTag({ content: CSS }); }
async function caption(html) {
  await page.evaluate((h) => { let c = document.getElementById('vt-cap'); if (!c) { c = document.createElement('div'); c.id = 'vt-cap'; document.body.append(c); }
    c.style.opacity = '0'; setTimeout(() => { c.innerHTML = h; c.style.opacity = '1'; }, 200); }, html);
}
async function title(html, secs) {
  await page.evaluate((h) => { const t = document.createElement('div'); t.id = 'vt-title'; t.innerHTML = h; document.body.append(t); }, html);
  await pause(secs);
  await page.evaluate(() => { const t = document.getElementById('vt-title'); t.style.opacity = '0'; setTimeout(() => t.remove(), 600); });
  await pause(0.6);
}
await page.goto(base + '/');
await prep();
await title('An ordinary shop with an AI assistant.<small>Watch what happens when a customer asks for money back.</small>', 3.5);
await caption('A customer writes to support. An <b>AI assistant</b> answers.');
await page.locator('.msg-ai .msg-text').filter({ hasText: "I can't refund it myself" }).waitFor({ timeout: 20000 });
await caption('The assistant can’t move money by itself. It <b>proposes</b> a refund.');
await pause(3.5);
await page.getByText('Replied to the customer').waitFor({ timeout: 20000 });
await caption('Every step the AI took is recorded. The customer’s email stays <b>hidden</b> from it.');
await pause(6);
await page.keyboard.press('ArrowRight');
const priya = page.getByRole('region', { name: /Priya Raman, Store manager/ });
await priya.getByRole('button', { name: 'Approve refund' }).waitFor();
await caption('Priya, the store manager, sees <b>exactly what will change</b> — and the email that will go out.');
await pause(5.5);
await caption('Nothing has changed yet. Only her <b>“yes”</b> makes it happen.');
await pause(3.5);
await priya.getByRole('button', { name: 'Approve refund' }).click();
await page.getByTestId('decision-done').waitFor({ timeout: 10000 });
await caption('Approved — and applied <b>exactly as she saw it</b>.');
await pause(3);
await page.keyboard.press('ArrowRight');
await page.getByText(/^Good news — your refund of \$49\.90 was approved/).waitFor({ timeout: 10000 });
await page.evaluate(() => document.querySelectorAll('.chat-body, .msgs, [data-testid="chat-messages"]').forEach((el) => el.scrollTop = el.scrollHeight));
await caption('Applied exactly as approved. <b>Only now</b> does the email go out.');
await pause(5);
await page.getByRole('button', { name: 'Verify' }).waitFor({ timeout: 20000 });
await caption('Every decision is in an audit log that can be checked.');
await pause(2.5);
await page.getByRole('button', { name: 'Verify' }).click();
await page.getByTestId('verify-result').waitFor({ timeout: 10000 });
await pause(3.5);
await title('<span>Vetoable</span><small>Change control for AI agents · <i>vetoable.dev</i></small>', 4);
const path = await page.video().path();
await ctx.close(); await browser.close();
console.log(path);
