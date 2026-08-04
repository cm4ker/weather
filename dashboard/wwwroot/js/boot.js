// Экран загрузки: климатические полосы 1916 → 2026 проявляются по мере
// прогресса. Фазы: загрузка WASM (её процент отдаёт сам Blazor через
// --blazor-load-percentage), затем скачивание, разбор и отрисовка — их
// сообщает приложение через window.__boot.phase().
(() => {
    const root = document.getElementById('boot');
    if (!root) return;

    const stripesEl = root.querySelector('.boot-stripes');
    const barEl = root.querySelector('.boot-bar-fill');
    const pctEl = root.querySelector('.boot-pct');
    const labelEl = root.querySelector('.boot-label');
    const reduceMotion = matchMedia('(prefers-reduced-motion: reduce)').matches;

    const FIRST_YEAR = 1916;
    const LAST_YEAR = 2026;
    const STRIPES = 56;

    const PHASES = {
        app: { from: 0.00, to: 0.50, label: 'Загружаем приложение' },
        data: { from: 0.50, to: 0.82, label: 'Скачиваем архив наблюдений' },
        parse: { from: 0.82, to: 0.92, label: 'Разбираем суточные записи' },
        charts: { from: 0.92, to: 1.00, label: 'Строим графики' }
    };
    const ORDER = ['app', 'data', 'parse', 'charts'];

    // Шкала RdBu — та же, что у полос на самом дашборде
    const SCALE = ['#053061', '#2166ac', '#4393c3', '#92c5de', '#d1e5f0',
                   '#fddbc7', '#f4a582', '#d6604d', '#b2182b'];

    function scaleColor(t) {
        const x = Math.min(1, Math.max(0, t)) * (SCALE.length - 1);
        const i = Math.min(SCALE.length - 2, Math.floor(x));
        const k = x - i;
        const a = SCALE[i], b = SCALE[i + 1];
        const mix = j => Math.round(
            parseInt(a.substr(1 + j * 2, 2), 16) * (1 - k) +
            parseInt(b.substr(1 + j * 2, 2), 16) * k);
        return `rgb(${mix(0)},${mix(1)},${mix(2)})`;
    }

    // Правдоподобная последовательность аномалий: потепление плюс
    // межгодовой разброс. Детерминированная — без Math.random.
    const stripes = [];
    for (let i = 0; i < STRIPES; i++) {
        const p = i / (STRIPES - 1);
        const noise = Math.sin(i * 2.399) * 0.3 + Math.sin(i * 0.917) * 0.16;
        const anomaly = -0.72 + 1.75 * Math.pow(p, 1.7) + noise;
        const el = document.createElement('i');
        el.style.background = scaleColor(0.5 + anomaly * 0.55);
        stripesEl.appendChild(el);
        stripes.push(el);
    }

    // Справа — год, до которого «дошла» загрузка: 1916 → 2026
    const yearsEl = root.querySelector('.boot-years');
    if (yearsEl) yearsEl.innerHTML = `<span>${FIRST_YEAR}</span><span class="boot-year-now">${FIRST_YEAR}</span>`;
    const yearNowEl = root.querySelector('.boot-year-now');

    let target = 0;      // куда тянем полосу
    let shown = 0;       // где она сейчас
    let phaseIdx = 0;    // текущая фаза, назад не откатывается
    let revealed = -1;
    let finished = false;
    let elapsed = 0;

    function setLabel(text) {
        if (labelEl.textContent !== text) labelEl.textContent = text;
    }

    function report(phase, fraction, note) {
        const idx = ORDER.indexOf(phase);
        if (idx < 0 || idx < phaseIdx || finished) return;
        phaseIdx = idx;
        const p = PHASES[phase];
        const f = Math.min(1, Math.max(0, fraction || 0));
        target = Math.max(target, p.from + (p.to - p.from) * f);
        setLabel(note ? `${p.label} · ${note}` : `${p.label}…`);
    }

    function appHasRendered() {
        const app = document.getElementById('app');
        return !!app && app.querySelector('.page-header, .mud-alert') !== null;
    }

    // Blazor выставляет процент загрузки ресурсов на <html>
    function frameworkFraction() {
        const raw = getComputedStyle(document.documentElement)
            .getPropertyValue('--blazor-load-percentage');
        const value = parseFloat(raw);
        return isNaN(value) ? 0 : Math.min(1, value / 100);
    }

    function render() {
        const pct = Math.min(100, shown * 100);
        barEl.style.width = pct.toFixed(1) + '%';
        pctEl.textContent = Math.round(pct) + ' %';

        const n = Math.round(shown * STRIPES);
        if (n !== revealed) {
            const lo = Math.min(n, revealed < 0 ? 0 : revealed);
            for (let i = Math.max(0, lo); i < STRIPES; i++) {
                stripes[i].classList.toggle('on', i < n);
                stripes[i].classList.toggle('edge', i === n - 1);
            }
            revealed = n;
            if (yearNowEl) yearNowEl.textContent = FIRST_YEAR + Math.round((LAST_YEAR - FIRST_YEAR) * shown);
        }
    }

    let last = performance.now();
    function frame(now) {
        const dt = Math.min(0.05, (now - last) / 1000);
        last = now;
        elapsed += dt;

        if (phaseIdx === 0) {
            // Пока грузится сам WASM, подтягиваем полосу: процент от Blazor
            // приходит рывками, а между ними она должна ползти сама.
            const p = PHASES.app;
            const creep = (1 - Math.exp(-elapsed / 2.8)) * 0.86;
            const f = Math.max(frameworkFraction(), creep);
            target = Math.max(target, p.from + (p.to - p.from) * f);
        }

        shown += (target - shown) * (1 - Math.exp(-7 * dt));
        if (target - shown < 0.0005) shown = target;
        render();

        // Приложение отрисовалось, а done() не позвало — значит, в браузере
        // осталась старая сборка (поймали момент выкладки). Пустой #app до
        // старта Blazor под это условие не попадает, так что на медленной
        // связи страховка не сработает раньше времени.
        if (!finished && elapsed > 6 && appHasRendered()) window.__boot.done();

        if (!(finished && shown > 0.995)) requestAnimationFrame(frame);
        else dismiss();
    }

    let dismissed = false;
    function dismiss() {
        if (dismissed) return;
        dismissed = true;
        shown = 1;
        render();
        root.classList.add('boot-out');
        document.body.classList.remove('booting');
        setTimeout(() => root.remove(), 500);
    }

    window.__boot = {
        phase: report,
        done() {
            if (finished) return;
            finished = true;
            phaseIdx = ORDER.length;
            target = 1;
            setLabel('Готово');
            setTimeout(dismiss, 900); // страховка, если кадры встали
        },
        fail(message) {
            finished = true;
            setLabel(message || 'Не удалось загрузить данные');
            root.classList.add('boot-failed');
            document.body.classList.remove('booting');
        }
    };

    render();
    if (reduceMotion) root.classList.add('boot-still');
    requestAnimationFrame(frame);
})();
