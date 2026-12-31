const ICONS = {
  home: `<path d="M3 10.5 12 3l9 7.5"/><path d="M5 9.5V21h14V9.5"/><path d="M9.5 21v-6h5v6"/>`,
  phone: `<rect x="7" y="2.5" width="10" height="19" rx="2.5"/><path d="M10.5 18.5h3"/>`,
  laptop: `<rect x="4" y="5" width="16" height="11" rx="2"/><path d="M2 20h20"/>`,
  tablet: `<rect x="4" y="2.5" width="16" height="19" rx="2.5"/><path d="M10 18.5h4"/>`,
  devices: `<rect x="2.5" y="4" width="13" height="10" rx="2"/><path d="M6 18h6M9 14v4"/><rect x="16.5" y="8" width="5" height="12" rx="1.5"/>`,
  folder: `<path d="M3 7a2 2 0 0 1 2-2h4l2 2h8a2 2 0 0 1 2 2v8a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2z"/>`,
  clipboard: `<rect x="5" y="4" width="14" height="17" rx="2"/><path d="M9 4h6v3H9z"/><path d="M8.5 11h7M8.5 15h5"/>`,
  bell: `<path d="M18 8a6 6 0 0 0-12 0c0 7-3 7-3 9h18c0-2-3-2-3-9"/><path d="M10 21h4"/>`,
  mirror: `<rect x="2.5" y="4" width="19" height="13" rx="2"/><path d="M8 21h8M12 17v4"/>`,
  camera: `<path d="M4 8h3l1.5-2h7L17 8h3a1 1 0 0 1 1 1v9a1 1 0 0 1-1 1H4a1 1 0 0 1-1-1V9a1 1 0 0 1 1-1z"/><circle cx="12" cy="13.5" r="3.5"/>`,
  record: `<circle cx="12" cy="12" r="8.5"/><circle cx="12" cy="12" r="3.5" fill="currentColor" stroke="none"/>`,
  settings: `<path d="M4 7h10M18 7h2M4 17h2M10 17h10"/><circle cx="16" cy="7" r="2"/><circle cx="8" cy="17" r="2"/>`,
  check: `<path d="m5 12.5 4.2 4.2L19 7"/>`,
  arrowRight: `<path d="M5 12h14M13 6l6 6-6 6"/>`,
  arrowUp: `<path d="M12 19V5M6 11l6-6 6 6"/>`,
  arrowDown: `<path d="M12 5v14M6 13l6 6 6-6"/>`,
  refresh: `<path d="M20 11a8 8 0 0 0-14.9-3M4 4v4h4M4 13a8 8 0 0 0 14.9 3M20 20v-4h-4"/>`,
  usb: `<path d="M9 2v6M15 2v6"/><path d="M6 8h12v4a6 6 0 0 1-12 0z"/><path d="M12 18v4"/>`,
  wifi: `<path d="M2.5 8.5a15 15 0 0 1 19 0M5.5 12a10.5 10.5 0 0 1 13 0M8.5 15.5a6 6 0 0 1 7 0"/><circle cx="12" cy="19" r="1" fill="currentColor"/>`,
  file: `<path d="M6 2.5h8l4 4V21.5H6z"/><path d="M14 2.5v4h4"/>`,
  image: `<rect x="3" y="4" width="18" height="16" rx="2"/><circle cx="8.5" cy="9.5" r="1.5"/><path d="m4 17 5-4.5 3.5 3 3-2.5 4.5 4"/>`,
  download: `<path d="M12 3v12M7 11l5 5 5-5M4 21h16"/>`,
  mail: `<rect x="3" y="5" width="18" height="14" rx="2"/><path d="m3.5 6.5 8.5 6.5 8.5-6.5"/>`,
  message: `<path d="M21 12a8.5 8.5 0 0 1-12.5 7.5L3 21l1.5-4.6A8.5 8.5 0 1 1 21 12z"/>`,
  calendar: `<rect x="3.5" y="5" width="17" height="16" rx="2"/><path d="M3.5 10h17M8 3v4M16 3v4"/>`,
  battery: `<rect x="2.5" y="8" width="17" height="8" rx="2"/><path d="M22 11v2"/><rect x="5" y="10.5" width="8" height="3" rx=".5" fill="currentColor" stroke="none"/>`,
  alert: `<path d="M12 3.5 22 20H2z"/><path d="M12 9.5v5M12 17.5v.1"/>`,
  search: `<circle cx="11" cy="11" r="6.5"/><path d="m16 16 4.5 4.5"/>`,
  copy: `<rect x="8" y="8" width="12" height="12" rx="2"/><path d="M16 8V6a2 2 0 0 0-2-2H6a2 2 0 0 0-2 2v8a2 2 0 0 0 2 2h2"/>`,
  chevronRight: `<path d="m9 5 7 7-7 7"/>`,
  chevronDown: `<path d="m5 9 7 7 7-7"/>`,
  link: `<path d="M10 13a5 5 0 0 0 7.1 0l2.4-2.4a5 5 0 0 0-7.1-7.1L11 4.9"/><path d="M14 11a5 5 0 0 0-7.1 0L4.5 13.4a5 5 0 0 0 7.1 7.1L13 19.1"/>`,
  shield: `<path d="m12 3 9 4v5c0 5-3.8 8-9 9-5.2-1-9-4-9-9V7z"/><path d="M12 8v5M12 16.5v.1"/>`,
  external: `<path d="M14 4h6v6M20 4 10 14"/><path d="M18 14v5a1 1 0 0 1-1 1H5a1 1 0 0 1-1-1V7a1 1 0 0 1 1-1h5"/>`,
  clock: `<circle cx="12" cy="12" r="8.5"/><path d="M12 7.5V12l3 2"/>`,
  x: `<path d="M6 6l12 12M18 6 6 18"/>`,
  plus: `<path d="M12 5v14M5 12h14"/>`,
  send: `<path d="M21 3 10 14"/><path d="M21 3l-6.5 18-4-8-8-4z"/>`,
  play: `<path d="M8 5.5v13l10-6.5z"/>`,
  stop: `<rect x="6" y="6" width="12" height="12" rx="2"/>`,
  volume: `<path d="M4 9.5h4l5-4v13l-5-4H4z"/><path d="M16.5 9a4 4 0 0 1 0 6"/>`,
};

document.querySelectorAll('[data-icon]').forEach((el) => {
  const name = el.getAttribute('data-icon');
  if (ICONS[name]) {
    el.innerHTML = `<svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.8" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true">${ICONS[name]}</svg>`;
  }
});

document.querySelectorAll('[data-brand]').forEach((el) => {
  const bg = el.getAttribute('data-bg') || '#0B1F3A';
  el.innerHTML = `<svg viewBox="0 0 1024 1024" width="100%" height="100%" aria-hidden="true"><rect x="132" y="132" width="760" height="760" rx="176" fill="${bg}"/><rect x="212" y="352" width="76" height="320" rx="38" fill="#38BDF8"/><rect x="212" y="596" width="190" height="76" rx="38" fill="#38BDF8"/><rect x="454" y="352" width="76" height="320" rx="38" fill="#F8FAFC"/><rect x="582" y="352" width="230" height="76" rx="38" fill="#F8FAFC"/><rect x="659" y="352" width="76" height="320" rx="38" fill="#F8FAFC"/></svg>`;
});
