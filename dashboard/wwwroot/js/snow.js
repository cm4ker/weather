// Фоновая ASCII-погода: снег, звёзды, дождь и метель по циклу,
// глифы отталкиваются от курсора и сдуваются его движением.
(() => {
    const reduceMotion = matchMedia('(prefers-reduced-motion: reduce)').matches;
    const canvas = document.createElement('canvas');
    canvas.id = 'ascii-snow';
    document.body.prepend(canvas);
    const ctx = canvas.getContext('2d');

    const MODES = {
        snow:  { chars: ['*', '+', '·', '˚'],  vy: [12, 38],  vx: [0, 0],    sway: [8, 26], density: 1,   size: [10, 17], alpha: [0.08, 0.24], twinkle: false },
        stars: { chars: ['.', '·', '+', '*'],  vy: [0, 0],    vx: [0, 0],    sway: [0, 0],  density: 0.6, size: [8, 13],  alpha: [0.06, 0.22], twinkle: true },
        rain:  { chars: ['|', '.', ':'],       vy: [90, 170], vx: [6, 14],   sway: [0, 2],  density: 1.2, size: [9, 14],  alpha: [0.05, 0.15], twinkle: false },
        wind:  { chars: ['*', '+', '·'],       vy: [18, 45],  vx: [50, 110], sway: [2, 6],  density: 1,   size: [10, 16], alpha: [0.07, 0.20], twinkle: false }
    };
    const ORDER = ['snow', 'stars', 'rain', 'wind'];
    const AREA_PER_FLAKE = 14000;
    const MODE_DURATION = 10;   // секунд на режим
    const FADE = 1.6;           // секунд на появление/растворение глифа
    const MOUSE_R = 150;        // радиус влияния курсора

    let w = 0, h = 0, parts = [], mode = 'snow', modeT = 0, orderIdx = 0;
    const mouse = { x: -1e4, y: -1e4, vx: 0, vy: 0 };

    const rnd = (a, b) => a + Math.random() * (b - a);
    const pick = arr => arr[Math.random() * arr.length | 0];

    function spawn(m, anywhere) {
        const c = MODES[m];
        return {
            m,
            x: Math.random() * w,
            y: anywhere || c.twinkle ? Math.random() * h : -24,
            vy: rnd(c.vy[0], c.vy[1]),
            vx: rnd(c.vx[0], c.vx[1]),
            amp: rnd(c.sway[0], c.sway[1]),
            ph: rnd(0, Math.PI * 2),
            om: rnd(0.3, 0.9),
            ch: pick(c.chars),
            s: rnd(c.size[0], c.size[1]),
            a: rnd(c.alpha[0], c.alpha[1]),
            ox: 0, oy: 0, kx: 0, ky: 0,
            life: 0, dying: false
        };
    }

    const targetCount = m => Math.min(170, Math.round(w * h / AREA_PER_FLAKE * MODES[m].density));

    function setMode(m) {
        if (!MODES[m] || m === mode) return;
        mode = m;
        modeT = 0;
        for (const p of parts) p.dying = true;
        for (let i = 0, n = targetCount(m); i < n; i++) parts.push(spawn(m, true));
    }

    function resize() {
        w = canvas.width = innerWidth;
        h = canvas.height = innerHeight;
        parts = [];
        for (let i = 0, n = targetCount(mode); i < n; i++) {
            const p = spawn(mode, true);
            p.life = 1;
            parts.push(p);
        }
        if (reduceMotion) drawStatic();
    }

    function drawStatic() {
        ctx.clearRect(0, 0, w, h);
        ctx.textBaseline = 'top';
        for (const p of parts) {
            ctx.font = p.s + 'px "JetBrains Mono", monospace';
            ctx.fillStyle = 'rgba(195,194,183,' + p.a + ')';
            ctx.fillText(p.ch, p.x, p.y);
        }
    }

    function step(dt) {
        modeT += dt;
        if (modeT > MODE_DURATION) {
            orderIdx = (orderIdx + 1) % ORDER.length;
            setMode(ORDER[orderIdx]);
        }

        const gust = 0.7 + 0.6 * Math.sin(performance.now() / 1000 * 0.35);
        ctx.clearRect(0, 0, w, h);
        ctx.textBaseline = 'top';
        mouse.vx *= 0.9;
        mouse.vy *= 0.9;

        for (let i = parts.length - 1; i >= 0; i--) {
            const p = parts[i];
            p.life += (p.dying ? -dt : dt) / FADE;
            if (p.dying && p.life <= 0) { parts.splice(i, 1); continue; }
            if (p.life > 1) p.life = 1;

            const c = MODES[p.m];
            const windK = p.m === 'wind' ? gust : 1;
            p.ph += p.om * dt;
            p.y += p.vy * dt;
            p.x += p.vx * windK * dt;
            if (!c.twinkle) {
                if (p.y > h + 24) {
                    if (p.dying) { parts.splice(i, 1); continue; }
                    Object.assign(p, spawn(p.m, false), { life: p.life });
                }
                if (p.x > w + 24) p.x = -24;
            }

            // Курсор: отталкивание + сдув по скорости движения мыши
            const gx = p.x + Math.sin(p.ph) * p.amp + p.ox;
            const gy = p.y + p.oy;
            const dx = gx - mouse.x, dy = gy - mouse.y;
            const d2 = dx * dx + dy * dy;
            if (d2 < MOUSE_R * MOUSE_R && d2 > 1) {
                const d = Math.sqrt(d2);
                const f = 1 - d / MOUSE_R;
                p.kx += (dx / d) * f * 1100 * dt + mouse.vx * f * 8 * dt;
                p.ky += (dy / d) * f * 1100 * dt + mouse.vy * f * 8 * dt;
            }
            const damp = Math.exp(-3 * dt);
            p.kx *= damp; p.ky *= damp;
            p.ox = (p.ox + p.kx * dt) * Math.exp(-1.2 * dt);
            p.oy = (p.oy + p.ky * dt) * Math.exp(-1.2 * dt);

            const tw = c.twinkle ? 0.6 + 0.4 * Math.sin(p.ph * 2.2) : 1;
            const alpha = p.a * Math.max(0, p.life) * tw;
            ctx.font = p.s + 'px "JetBrains Mono", monospace';
            ctx.fillStyle = 'rgba(195,194,183,' + alpha.toFixed(3) + ')';
            ctx.fillText(p.ch, gx, gy);
        }
    }

    let last = performance.now();
    function frame(now) {
        const dt = Math.min(0.05, (now - last) / 1000);
        last = now;
        if (!document.hidden) step(dt);
        requestAnimationFrame(frame);
    }

    addEventListener('resize', resize);
    addEventListener('mousemove', e => {
        if (mouse.x > -1e3) {
            mouse.vx = mouse.vx * 0.6 + (e.clientX - mouse.x) * 0.4;
            mouse.vy = mouse.vy * 0.6 + (e.clientY - mouse.y) * 0.4;
        }
        mouse.x = e.clientX;
        mouse.y = e.clientY;
    });

    resize();
    if (!reduceMotion) requestAnimationFrame(frame);

    // Ручное переключение из консоли: __weather.set('rain' | 'snow' | 'stars' | 'wind')
    window.__weather = { set: setMode, modes: Object.keys(MODES), get mode() { return mode; } };
})();
