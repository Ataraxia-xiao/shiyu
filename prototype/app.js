/* 拾语 · 原型交互脚本（仅用于设计评审演示） */
(function () {
  const $ = (s, el = document) => el.querySelector(s);
  const $$ = (s, el = document) => Array.from(el.querySelectorAll(s));

  const pageMeta = {
    dashboard: ['首页', '碎片时间 · 拾语成章'],
    study: ['学习', '专注当下这一张卡片'],
    wordbooks: ['词书', '职场 · 雅思 · 日常 · 技术'],
    ai: ['AI 助手', '可插拔的智能增强层'],
    stats: ['统计', '看见每一次积累'],
    settings: ['设置', '本机数据 · 随时可带走'],
  };

  /* ---------- navigation ---------- */
  function switchScreen(name) {
    $$('.screen').forEach(s => s.classList.toggle('active', s.id === 'screen-' + name));
    $$('.nav-item').forEach(b => b.classList.toggle('active', b.dataset.screen === name));
    const meta = pageMeta[name] || pageMeta.dashboard;
    $('#pageTitle').textContent = meta[0];
    $('#pageSub').textContent = meta[1];
    if (name === 'study' && !state.sessionStarted) startSession(state.minutes);
  }

  $('#nav').addEventListener('click', e => {
    const btn = e.target.closest('.nav-item');
    if (btn) switchScreen(btn.dataset.screen);
  });
  document.addEventListener('click', e => {
    const go = e.target.closest('[data-goto]');
    if (go) switchScreen(go.dataset.goto);
  });

  /* ---------- theme ---------- */
  const root = document.documentElement;
  $('#themeToggle').addEventListener('click', () => {
    const dark = root.dataset.theme === 'dark';
    root.dataset.theme = dark ? 'light' : 'dark';
    $('#themeToggle').innerHTML = dark
      ? '<svg class="icon"><use href="#i-moon"/></svg><span>切换深色模式</span>'
      : '<svg class="icon"><use href="#i-sun"/></svg><span>切换浅色模式</span>';
    toast(dark ? '已切换为浅色主题' : '已切换为深色主题');
  });

  /* ---------- toast ---------- */
  let toastTimer;
  function toast(msg) {
    const t = $('#toast');
    t.textContent = msg;
    t.classList.add('show');
    clearTimeout(toastTimer);
    toastTimer = setTimeout(() => t.classList.remove('show'), 2200);
  }

  /* ---------- dashboard time budget ---------- */
  const state = {
    minutes: 15,
    sessionStarted: false,
    queue: [],
    index: 0,
    flipped: false,
    answered: 0,
    againCount: 0,
    newCount: 0,
    reviewCount: 0,
  };

  const budgetTable = {
    5:  { review: 12, new: 0, time: 4 },
    15: { review: 18, new: 8, time: 14 },
    30: { review: 18, new: 16, time: 28 },
    45: { review: 18, new: 24, time: 42 },
  };

  function updatePreview() {
    const b = budgetTable[state.minutes] || budgetTable[15];
    $('#pvReview').textContent = b.review;
    $('#pvNew').textContent = b.new;
    $('#pvTime').textContent = b.time + ' 分钟';
  }

  $('#timeChips').addEventListener('click', e => {
    const chip = e.target.closest('.time-chip');
    if (!chip) return;
    $$('.time-chip').forEach(c => c.classList.remove('active'));
    chip.classList.add('active');
    state.minutes = Number(chip.dataset.minutes);
    updatePreview();
  });

  /* ---------- study session ---------- */
  const words = [
    { word: 'allocate', phonetic: '/ˈæləkeɪt/', pos: 'v.', meaning: '分配；拨出（时间、资金、资源）', example: 'We should allocate more time to testing before the release.', exampleCn: '发布前我们应该给测试分配更多时间。', mnemonic: '💡 记忆：al（向）+ loc（地方）→ 往某个地方放 → 分配', book: '职场高频', isNew: true },
    { word: 'deadline', phonetic: '/ˈdedlaɪn/', pos: 'n.', meaning: '截止日期；最后期限', example: 'Can we move the deadline to next Wednesday?', exampleCn: '我们能把截止日期改到下周三吗？', mnemonic: '💡 记忆：dead（死）+ line（线）→ 不可越过的线 → 截止日期', book: '职场高频', isNew: false },
    { word: 'clarify', phonetic: '/ˈklærəfaɪ/', pos: 'v.', meaning: '澄清；使更清楚', example: 'Could you clarify what you mean by “soon”?', exampleCn: '你能说清楚“很快”具体指什么时候吗？', mnemonic: '💡 记忆：clar（清楚）+ ify（使…）→ 使清楚', book: '职场高频', isNew: true },
    { word: 'sustainable', phonetic: '/səˈsteɪnəbl/', pos: 'adj.', meaning: '可持续的；可长期维持的', example: 'The report focuses on sustainable urban development.', exampleCn: '这份报告关注可持续的城市发展。', mnemonic: '💡 记忆：sustain（维持）+ able（能…的）', book: '雅思核心', isNew: true },
    { word: 'assumption', phonetic: '/əˈsʌmpʃn/', pos: 'n.', meaning: '假设；假定', example: 'This plan is based on a risky assumption.', exampleCn: '这个计划建立在一个有风险的假设上。', mnemonic: '💡 记忆：assume（假设）+ tion → 假设', book: '雅思核心', isNew: false },
    { word: 'trade-off', phonetic: '/ˈtreɪd ɔːf/', pos: 'n.', meaning: '权衡；取舍', example: 'There is always a trade-off between speed and quality.', exampleCn: '速度与质量之间总要有所取舍。', mnemonic: '💡 记忆：trade（交换）+ off → 交换掉一部分 → 取舍', book: '职场高频', isNew: true },
    { word: 'deprecate', phonetic: '/ˈdeprəkeɪt/', pos: 'v.', meaning: '弃用（软件接口等）；不赞成', example: 'This endpoint will be deprecated in the next major release.', exampleCn: '这个接口将在下个大版本中被弃用。', mnemonic: '💡 记忆：de（向下）+ prec（祈祷）→ 不再推荐 → 弃用', book: '程序员英语', isNew: true },
    { word: 'itinerary', phonetic: '/aɪˈtɪnərəri/', pos: 'n.', meaning: '行程；旅行计划', example: 'Our itinerary includes two days in Edinburgh.', exampleCn: '我们的行程包括在爱丁堡待两天。', mnemonic: '💡 记忆：itiner（旅行）+ ary → 行程单', book: '日常口语', isNew: true },
  ];

  function startSession(minutes) {
    const b = budgetTable[minutes] || budgetTable[15];
    const count = Math.min(words.length, Math.max(3, Math.min(b.review + b.new, 12)));
    state.queue = words.slice(0, count).map(w => ({ ...w }));
    state.index = 0; state.answered = 0; state.againCount = 0; state.newCount = 0; state.reviewCount = 0;
    state.sessionStarted = true; state.flipped = false;
    $('#studyEmpty').classList.add('hidden');
    $('#studyStage').classList.remove('hidden');
    $('#studyModeLabel').textContent = minutes <= 5 ? '5 分钟 · 极速复习' : minutes + ' 分钟 · 标准学习';
    renderCard();
  }

  function renderCard() {
    if (state.index >= state.queue.length) { finishSession(); return; }
    const w = state.queue[state.index];
    state.flipped = false;
    $('#cardWord').textContent = w.word;
    $('#cardWordBack').textContent = w.word;
    $('#cardPhonetic').textContent = w.phonetic;
    $('#cardBook').textContent = w.book;
    $('#cardState').textContent = w.isNew ? '新词' : '复习';
    $('#cardState2').textContent = w.isNew ? '新词' : '复习';
    $('#cardPos').textContent = w.pos;
    $('#cardMeaning').textContent = w.meaning;
    $('#cardExample').textContent = w.example;
    $('#cardExampleCn').textContent = w.exampleCn;
    $('#cardMnemonic').textContent = w.mnemonic;
    const front = $('#cardFront'), back = $('#cardBack');
    front.classList.remove('hidden', 'flip-out');
    back.classList.add('hidden'); back.classList.remove('flip-in');
    $('#ratingRow').classList.remove('ready');
    $('#studyTip').textContent = '先翻面查看释义，再诚实评分——算法会决定下次什么时候再见它。';
    $('#studyCounter').textContent = (state.index + 1) + ' / ' + state.queue.length;
    $('#studyProgressBar').style.width = Math.round(state.index / state.queue.length * 100) + '%';
  }

  function flipCard() {
    if (!state.sessionStarted || state.index >= state.queue.length) return;
    const front = $('#cardFront'), back = $('#cardBack');
    state.flipped = !state.flipped;
    if (state.flipped) {
      front.classList.add('flip-out');
      setTimeout(() => {
        front.classList.add('hidden');
        back.classList.remove('hidden');
        back.classList.add('flip-in');
      }, 150);
      $('#ratingRow').classList.add('ready');
      $('#studyTip').textContent = '按 1–4 或点击按钮评分 · Again 的词会在本轮末尾再出现一次';
    } else {
      back.classList.add('hidden'); back.classList.remove('flip-in');
      front.classList.remove('hidden', 'flip-out');
      $('#ratingRow').classList.remove('ready');
    }
  }

  $('#flashcard').addEventListener('click', flipCard);
  $('#speakBtn').addEventListener('click', e => { e.stopPropagation(); toast('🔊 正在朗读（系统 TTS）'); });

  function rate(rating) {
    if (!state.flipped || state.index >= state.queue.length) return;
    const w = state.queue[state.index];
    state.answered++;
    if (w.isNew) state.newCount++; else state.reviewCount++;
    if (rating === 1) {
      state.againCount++;
      if (!w.requeued) { w.requeued = true; state.queue.push({ ...w, isNew: false, requeued: true }); }
    }
    state.index++;
    renderCard();
  }
  $$('.rate-btn').forEach(btn => btn.addEventListener('click', () => rate(Number(btn.dataset.rating))));

  document.addEventListener('keydown', e => {
    if (!$('#screen-study').classList.contains('active')) return;
    if (e.code === 'Space') { e.preventDefault(); flipCard(); }
    if (['1', '2', '3', '4'].includes(e.key)) rate(Number(e.key));
  });

  function finishSession() {
    state.sessionStarted = false;
    if (state.answered === 0) {
      $('#studyStage').classList.add('hidden');
      $('#studyEmpty').classList.remove('hidden');
      return;
    }
    $('#sumTotal').textContent = state.answered;
    $('#sumNew').textContent = state.newCount;
    $('#sumReview').textContent = state.reviewCount;
    $('#sumAgain').textContent = state.againCount;
    const correct = state.answered - state.againCount;
    $('#sumAcc').textContent = Math.round(correct / state.answered * 100) + '%';
    $('#summarySub').textContent = '5 分钟极速复习 · 已完成今日保底打卡';
    $('#sessionSummary').classList.remove('hidden');
  }

  $('#summaryDoneBtn').addEventListener('click', () => {
    $('#sessionSummary').classList.add('hidden');
    switchScreen('dashboard');
    toast('已记录今日学习 · 连续 5 天');
  });
  $('#summaryAiBtn').addEventListener('click', () => {
    $('#sessionSummary').classList.add('hidden');
    switchScreen('ai');
  });
  $('#exitStudyBtn').addEventListener('click', () => {
    if (state.sessionStarted) { toast('已暂停学习，进度已保留'); state.sessionStarted = false; }
    $('#studyStage').classList.add('hidden');
    $('#studyEmpty').classList.remove('hidden');
    switchScreen('dashboard');
  });
  $('#startSessionBtn').addEventListener('click', () => {
    // 模拟从首页点击开始：重置并切换到学习页
    state.sessionStarted = false;
    switchScreen('study');
  });

  /* ---------- wordbooks enroll ---------- */
  $$('.enroll-btn').forEach(btn => btn.addEventListener('click', () => {
    const card = btn.closest('.wb-card');
    card.classList.add('enrolled');
    const top = $('.wb-top', card);
    top.insertAdjacentHTML('beforeend', '<span class="enrolled-tag"><svg class="icon"><use href="#i-check"/></svg> 已加入</span>');
    btn.textContent = '加入成功 · 开始学习';
    btn.classList.remove('enroll-btn');
    btn.addEventListener('click', () => switchScreen('study'), { once: true });
    toast('已加入学习计划');
  }));

  /* ---------- AI tabs ---------- */
  $('#aiSubnav').addEventListener('click', e => {
    const tab = e.target.closest('.ai-tab');
    if (!tab) return;
    $$('.ai-tab').forEach(t => t.classList.toggle('active', t === tab));
    $$('.ai-panel').forEach(p => p.classList.toggle('active', p.dataset.aiPanel === tab.dataset.ai));
  });
  $$('.scene-pill').forEach(p => p.addEventListener('click', () => {
    $$('.scene-pill').forEach(x => x.classList.remove('active'));
    p.classList.add('active');
  }));
  $$('.quiz-option').forEach(o => o.addEventListener('click', () => {
    $$('.quiz-option', o.closest('.quiz-options')).forEach(x => x.classList.remove('selected'));
    o.classList.add('selected');
  }));

  /* ---------- settings segmented ---------- */
  $$('#dailySeg button').forEach(b => b.addEventListener('click', () => {
    $$('#dailySeg button').forEach(x => x.classList.remove('active'));
    b.classList.add('active');
  }));

  /* ---------- heatmap ---------- */
  (function renderHeatmap() {
    const wrap = $('#heatmap');
    if (!wrap) return;
    const total = 7 * 17;
    const seed = [0, 1, 4, 3, 0, 2, 4, 1, 0, 3, 2, 4, 4, 0, 1, 3, 2];
    for (let i = 0; i < total; i++) {
      const el = document.createElement('i');
      const level = i > total - 14 ? (i % 3 === 0 ? 0 : 1 + (i % 3)) : seed[(i * 7 + Math.floor(i / 7)) % seed.length];
      if (level > 0) el.className = 'hm-' + Math.min(4, level);
      wrap.appendChild(el);
    }
  })();

  /* ---------- onboarding ---------- */
  const onboard = { step: 1, books: ['职场高频', '雅思核心'], minutes: 15, level: '中' };
  function showOnboardStep(step) {
    onboard.step = step;
    $$('.onboard-step').forEach(el => el.classList.toggle('active', Number(el.dataset.step) === step));
    $$('.onboard-dots i').forEach((el, i) => el.classList.toggle('active', i === step - 1));
    $('#onboardStepNum').textContent = step;
    $('#onboardBack').disabled = step === 1;
    $('#onboardNext').textContent = step === 3 ? '开始使用拾语' : '下一步';
    const texts = {
      1: ['先选几本词书', '职场英语是必学项，雅思与日常可以同时积累。至少选 1 本，之后随时能改。'],
      2: ['每天想学多久？', '不用定长期计划，这个目标只影响每日目标环；忙的时候 5 分钟也算完成保底打卡。'],
      3: ['你的英语大概在什么水平？', '系统会据此决定新词难度与 AI 例句的复杂程度，之后在设置里随时可调。'],
    };
    $('#onboardTitle').textContent = texts[step][0];
    $('#onboardDesc').textContent = texts[step][1];
  }
  $$('.ob-book').forEach(b => b.addEventListener('click', () => {
    b.classList.toggle('selected');
    const sel = $$('.ob-book.selected');
    if (sel.length === 0) { b.classList.add('selected'); toast('至少保留 1 本词书'); }
  }));
  $$('.ob-time').forEach(b => b.addEventListener('click', () => {
    $$('.ob-time').forEach(x => x.classList.remove('selected'));
    b.classList.add('selected'); onboard.minutes = Number(b.dataset.min);
  }));
  $$('.ob-level').forEach(b => b.addEventListener('click', () => {
    $$('.ob-level').forEach(x => x.classList.remove('selected'));
    b.classList.add('selected'); onboard.level = b.dataset.level;
  }));
  $('#onboardBack').addEventListener('click', () => { if (onboard.step > 1) showOnboardStep(onboard.step - 1); });
  $('#onboardNext').addEventListener('click', () => {
    if (onboard.step < 3) { showOnboardStep(onboard.step + 1); return; }
    onboard.books = $$('.ob-book.selected').map(b => b.dataset.book);
    $('#onboarding').classList.add('hidden');
    state.minutes = onboard.minutes;
    $$('.time-chip').forEach(c => c.classList.toggle('active', Number(c.dataset.minutes) === onboard.minutes));
    updatePreview();
    switchScreen('dashboard');
    toast('已为你生成学习计划：' + onboard.books.join('、'));
  });

  /* ---------- init ---------- */
  updatePreview();
  showOnboardStep(1);
  // 原型每次打开先展示首次引导，方便评审；点击"开始使用拾语"即进入首页
})();
