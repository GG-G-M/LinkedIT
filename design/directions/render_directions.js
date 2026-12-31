// Screenshot the five direction pages at true 1440x900 and 390x844 viewports.
// Usage: node render_directions.js
const path = require('path');
const fs = require('fs');
const puppeteer = require('C:/Users/gilgr/Documents/Obsidian Vault/Projects/IT23 Qualifying Exam/tools/node_modules/puppeteer-core');

const ROOT = __dirname;
const CHROME = 'C:/Program Files/Google/Chrome/Application/chrome.exe';
const PAGES = ['style-1-industry', 'style-2-modern', 'style-3-command', 'style-4-friendly', 'style-5-brutalist'];
const SIZES = [
  { name: 'desktop', width: 1440, height: 900 },
  { name: 'mobile', width: 390, height: 844 },
];

(async () => {
  const browser = await puppeteer.launch({ executablePath: CHROME, headless: 'new', args: ['--disable-gpu', '--hide-scrollbars'] });
  for (const page of PAGES) {
    for (const s of SIZES) {
      const outDir = path.join(ROOT, 'png', s.name);
      fs.mkdirSync(outDir, { recursive: true });
      const tab = await browser.newPage();
      await tab.setViewport({ width: s.width, height: s.height, deviceScaleFactor: 1 });
      await tab.goto('file:///' + path.join(ROOT, page + '.html').replace(/\\/g, '/'), { waitUntil: 'networkidle0', timeout: 60000 });
      await tab.evaluate(() => document.fonts.ready);
      await new Promise((r) => setTimeout(r, 400));
      await tab.screenshot({ path: path.join(outDir, page + '.png') });
      const m = await tab.evaluate(() => ({ sw: document.documentElement.scrollWidth, sh: document.documentElement.scrollHeight }));
      console.log(`${page} ${s.name}: ${m.sw}x${m.sh}`);
      await tab.close();
    }
  }
  await browser.close();
})();
