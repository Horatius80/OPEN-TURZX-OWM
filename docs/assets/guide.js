(function () {
  const root = document.documentElement;
  const isEn = (root.lang || '').toLowerCase().startsWith('en');
  const saved = localStorage.getItem('otz-guide-theme') || 'dark';
  root.setAttribute('data-theme', saved);

  // Switch all guide screenshots between dark and light variants (keep weather icon sheet on dark backdrop for contrast)
  const guideImgs = Array.from(document.querySelectorAll('img')).filter((img) => {
    const raw = img.getAttribute('src') || '';
    return raw.includes('images/guide/') && !raw.endsWith('editor-weather-icons.png');
  });
  guideImgs.forEach((img) => {
    const darkSrc = img.getAttribute('src');
    const idx = darkSrc.lastIndexOf('/');
    img.dataset.darkSrc = darkSrc;
    img.dataset.lightSrc = darkSrc.slice(0, idx + 1) + 'light/' + darkSrc.slice(idx + 1);
  });

  function syncImages() {
    const isLight = root.getAttribute('data-theme') === 'light';
    guideImgs.forEach((img) => {
      const target = isLight ? img.dataset.lightSrc : img.dataset.darkSrc;
      if (target && img.getAttribute('src') !== target) img.setAttribute('src', target);
    });
  }

  const btn = document.getElementById('themeToggle');
  function syncBtn() {
    if (!btn) return;
    const isLight = root.getAttribute('data-theme') === 'light';
    btn.textContent = isEn
      ? (isLight ? '🌙 Dark' : '☀️ Light')
      : (isLight ? '🌙 Tmavý' : '☀️ Světlý');
  }
  syncBtn();
  syncImages();
  if (btn) {
    btn.addEventListener('click', () => {
      const next = root.getAttribute('data-theme') === 'light' ? 'dark' : 'light';
      root.setAttribute('data-theme', next);
      localStorage.setItem('otz-guide-theme', next);
      syncBtn();
      syncImages();
    });
  }

  // Click-to-zoom lightbox on all guide screenshots
  const lb = document.createElement('div');
  lb.className = 'lightbox';
  const lbImg = document.createElement('img');
  lb.appendChild(lbImg);
  document.body.appendChild(lb);
  lb.addEventListener('click', () => lb.classList.remove('open'));
  document.addEventListener('keydown', (e) => { if (e.key === 'Escape') lb.classList.remove('open'); });
  document.querySelectorAll('.shot img').forEach((img) => {
    img.title = isEn ? 'Click to zoom' : 'Kliknutím zvětšíte';
    img.addEventListener('click', () => {
      lbImg.src = img.src;
      lbImg.alt = img.alt;
      lb.classList.add('open');
    });
  });

  // Active TOC highlight
  const tocLinks = Array.from(document.querySelectorAll('.toc a'));
  if (tocLinks.length) {
    const sections = tocLinks.map((a) => document.querySelector(a.getAttribute('href'))).filter(Boolean);
    const onScroll = () => {
      let cur = sections[0];
      for (const s of sections) {
        if (s.getBoundingClientRect().top <= 110) cur = s;
      }
      tocLinks.forEach((a) => a.classList.toggle('active', cur && a.getAttribute('href') === '#' + cur.id));
    };
    window.addEventListener('scroll', onScroll, { passive: true });
    onScroll();
  }
})();
