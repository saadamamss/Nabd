/* Nabd landing page — language choice, document direction, and the one product URL,
   plus the motion layer (all optional: the page is complete without it).
   No external requests, no dependencies, no build step. */
(function () {
  'use strict';

  // The only coupling to the product: point this at the app's origin.
  var PRODUCT_URL = 'http://localhost:4200';
  var STORE_KEY = 'nabd-landing-lang';

  function all(selector) {
    return Array.prototype.slice.call(document.querySelectorAll(selector));
  }

  var blocks = all('[data-lang]');
  var description = document.querySelector('meta[name="description"]');
  var root = document.documentElement;
  var reducedMotion = window.matchMedia('(prefers-reduced-motion: reduce)');
  var finePointer = window.matchMedia('(hover: hover) and (pointer: fine)');
  var reveals = all('[data-reveal], [data-sequence]');
  var heroes = all('.hero-visual');
  var mastheads = all('.masthead');
  var parallaxBands = all('.band[data-parallax]');
  var revealObserver = null;
  var scrollQueued = false;

  function readSaved() {
    try {
      return window.localStorage.getItem(STORE_KEY);
    } catch (error) {
      return null;
    }
  }

  function save(lang) {
    try {
      window.localStorage.setItem(STORE_KEY, lang);
    } catch (error) {
      /* private mode: the choice simply does not persist */
    }
  }

  function activeBlock(lang) {
    return blocks.filter(function (block) {
      return block.getAttribute('data-lang') === lang;
    })[0];
  }

  function apply(lang, focusToggle) {
    var chosen = lang === 'en' ? 'en' : 'ar';

    blocks.forEach(function (block) {
      block.hidden = block.getAttribute('data-lang') !== chosen;
    });

    document.documentElement.lang = chosen;
    document.documentElement.dir = chosen === 'ar' ? 'rtl' : 'ltr';

    var active = activeBlock(chosen);
    if (active) {
      if (active.getAttribute('data-title')) {
        document.title = active.getAttribute('data-title');
      }
      if (description && active.getAttribute('data-description')) {
        description.setAttribute('content', active.getAttribute('data-description'));
      }
      if (focusToggle) {
        var toggle = active.querySelector('[data-lang-toggle]');
        if (toggle) toggle.focus();
      }
    }

    // A newly shown language block may already sit in the viewport; let the
    // observer see it again so its sections reveal instead of staying hidden.
    if (revealObserver) observeReveals();

    save(chosen);
    document.documentElement.setAttribute('data-ready', '');

    // Recompute the parallax for the block that is now visible (and clear it
    // for the one that just hid) instead of waiting for the next scroll.
    queueScroll();
    kick();
  }

  // ---------- Headlines: words, so each can rise out of a mask ----------
  // Whole words only: splitting Arabic by letter would break the joins.

  function splitWords(el) {
    if (el.getAttribute('data-split')) return;
    var words = el.textContent.replace(/\s+/g, ' ').trim().split(' ');
    el.setAttribute('data-split', '1');
    el.classList.add('is-split');
    el.textContent = '';
    words.forEach(function (word, index) {
      var outer = document.createElement('span');
      var inner = document.createElement('span');
      outer.className = 'word';
      inner.textContent = word;
      inner.style.setProperty('--i', String(index));
      outer.appendChild(inner);
      el.appendChild(outer);
      if (index < words.length - 1) el.appendChild(document.createTextNode(' '));
    });
  }

  all('.hero h1, h2').forEach(splitWords);

  // ---------- Motion: opt-in, native, and safe to omit ----------

  // The stagger is per group, so cards and steps arrive one after another
  // instead of all at once. Capped so a long list never feels slow.
  function setRevealDelays() {
    reveals.forEach(function (item) {
      var siblings = Array.prototype.filter.call(item.parentNode.children, function (child) {
        return child.hasAttribute('data-reveal');
      });
      var index = siblings.indexOf(item);
      if (index > 0) {
        item.style.setProperty('--reveal-delay', String(Math.min(index, 5)));
      }
    });
  }

  function observeReveals() {
    if (!revealObserver) return;
    reveals.forEach(function (item) {
      if (!item.classList.contains('in-view')) revealObserver.observe(item);
    });
  }

  function enableReveals() {
    if (reducedMotion.matches || !('IntersectionObserver' in window)) return;

    // Only now may CSS hide a section before it is revealed; without this
    // class, and without JS, every section stays visible.
    root.classList.add('motion-ready');

    if (!revealObserver) {
      revealObserver = new IntersectionObserver(
        function (entries) {
          entries.forEach(function (entry) {
            if (!entry.isIntersecting) return;
            entry.target.classList.add('in-view');
            revealObserver.unobserve(entry.target);
          });
        },
        { rootMargin: '0px 0px -8% 0px', threshold: 0.12 },
      );
      setRevealDelays();
    }

    observeReveals();
  }

  function disableReveals() {
    root.classList.remove('motion-ready');
    if (revealObserver) {
      revealObserver.disconnect();
      revealObserver = null;
    }
    reveals.forEach(function (item) {
      item.classList.add('in-view');
    });
    heroes.forEach(function (hero) {
      hero.style.transform = '';
    });
  }

  // ---------- Live chart in the product mock ----------
  // One shared series feeds every copy of the chart. Values are illustrative
  // and always stay inside the limit: the mock never shows a measured claim.

  var POINTS = 22;
  var STEP = 420 / (POINTS - 1);
  var BEAT = 1100;
  var series = [];
  var counter = 0;
  var beats = 0;
  var charts = all('.mock-chart')
    .map(function (el) {
      return {
        block: el.closest('[data-lang]'),
        area: el.querySelector('.chart-area'),
        line: el.querySelector('.chart-line'),
        dot: el.querySelector('.chart-dot'),
      };
    })
    .filter(function (chart) {
      return chart.area && chart.line && chart.dot;
    });
  var temps = all('[data-live-temp]');
  var rows = all('[data-live-row]');

  function nextTemp() {
    counter += 1;
    var t =
      -18.4 +
      1.5 * Math.sin(counter * 0.37) +
      0.8 * Math.sin(counter * 0.91 + 1.3) +
      (Math.random() - 0.5) * 0.5;
    return Math.max(-21.6, Math.min(-16.3, t));
  }

  function toY(temp) {
    return 34 + (-15 - temp) * 8;
  }

  function format(value) {
    return (value < 0 ? '\u2212' : '') + Math.abs(value).toFixed(1);
  }

  function smoothPath(pts) {
    var d = 'M' + pts[0][0].toFixed(1) + ' ' + pts[0][1].toFixed(1);
    for (var i = 0; i < pts.length - 1; i += 1) {
      var p0 = pts[i - 1] || pts[i];
      var p1 = pts[i];
      var p2 = pts[i + 1];
      var p3 = pts[i + 2] || p2;
      d +=
        ' C' +
        (p1[0] + (p2[0] - p0[0]) / 6).toFixed(1) + ' ' + (p1[1] + (p2[1] - p0[1]) / 6).toFixed(1) + ' ' +
        (p2[0] - (p3[0] - p1[0]) / 6).toFixed(1) + ' ' + (p2[1] - (p3[1] - p1[1]) / 6).toFixed(1) + ' ' +
        p2[0].toFixed(1) + ' ' + p2[1].toFixed(1);
    }
    return d;
  }

  function drawChart(frac) {
    if (!charts.length || series.length < POINTS + 1) return;
    var pts = [];
    for (var i = 0; i < POINTS; i += 1) {
      pts.push([(i - frac) * STEP, toY(series[i])]);
    }
    var head = series[POINTS - 1] + (series[POINTS] - series[POINTS - 1]) * frac;
    var headY = toY(head);
    pts.push([420, headY]);

    var line = smoothPath(pts);
    var area = line + ' L420 130 L' + pts[0][0].toFixed(1) + ' 130 Z';
    var top = ((headY / 130) * 100).toFixed(2) + '%';

    charts.forEach(function (chart) {
      if (chart.block && chart.block.hidden) return;
      chart.line.setAttribute('d', line);
      chart.area.setAttribute('d', area);
      chart.dot.style.top = top;
    });
  }

  function updateReadings() {
    var t = series[POINTS - 1];
    temps.forEach(function (el) {
      el.textContent = format(t);
    });
    rows.forEach(function (el) {
      var offset = el.getAttribute('data-live-row') === '0' ? 0.2 : 0.5;
      el.textContent = format(t + offset) + ' \u00b0C';
    });
  }

  function seedSeries() {
    while (series.length < POINTS + 1) series.push(nextTemp());
    updateReadings();
    drawChart(0);
  }

  // ---------- One frame loop: chart, pointer depth. Runs only while the hero is on screen. ----------

  var heroVisible = true;
  var rafId = 0;
  var last = 0;
  var acc = 0;
  var tx = 0;
  var ty = 0;
  var cx = 0;
  var cy = 0;

  function running() {
    return !reducedMotion.matches && heroVisible && !document.hidden;
  }

  function frame(now) {
    rafId = 0;
    if (!running()) return;

    acc += Math.min(now - last, 100);
    last = now;
    while (acc >= BEAT) {
      acc -= BEAT;
      series.shift();
      series.push(nextTemp());
      beats += 1;
      if (beats % 2 === 0) updateReadings();
    }
    drawChart(acc / BEAT);

    cx += (tx - cx) * 0.07;
    cy += (ty - cy) * 0.07;
    mastheads.forEach(function (masthead) {
      masthead.style.setProperty('--mx', cx.toFixed(3));
      masthead.style.setProperty('--my', cy.toFixed(3));
    });

    rafId = window.requestAnimationFrame(frame);
  }

  function kick() {
    if (rafId || !running()) return;
    last = window.performance.now();
    rafId = window.requestAnimationFrame(frame);
  }

  document.addEventListener('visibilitychange', kick);

  window.addEventListener(
    'pointermove',
    function (event) {
      if (reducedMotion.matches || !finePointer.matches) return;
      tx = (event.clientX / window.innerWidth - 0.5) * 2;
      ty = (event.clientY / window.innerHeight - 0.5) * 2;
    },
    { passive: true },
  );

  // Tilt on the two product panels, answering the pointer; spotlight on the cards.
  all('[data-tilt]').forEach(function (el) {
    el.addEventListener(
      'pointermove',
      function (event) {
        if (reducedMotion.matches || !finePointer.matches || event.pointerType === 'touch') return;
        var rect = el.getBoundingClientRect();
        var x = (event.clientX - rect.left) / rect.width;
        var y = (event.clientY - rect.top) / rect.height;
        el.style.setProperty('--px', ((x - 0.5) * 2).toFixed(3));
        el.style.setProperty('--py', ((y - 0.5) * 2).toFixed(3));
        el.style.setProperty('--lx', (x * 100).toFixed(1) + '%');
        el.style.setProperty('--ly', (y * 100).toFixed(1) + '%');
        el.classList.add('is-hot');
      },
      { passive: true },
    );
    el.addEventListener('pointerleave', function () {
      el.style.setProperty('--px', '0');
      el.style.setProperty('--py', '0');
      el.classList.remove('is-hot');
    });
  });

  all('.feature').forEach(function (card) {
    card.addEventListener(
      'pointermove',
      function (event) {
        var rect = card.getBoundingClientRect();
        card.style.setProperty('--spx', event.clientX - rect.left + 'px');
        card.style.setProperty('--spy', event.clientY - rect.top + 'px');
      },
      { passive: true },
    );
  });

  // ---------- Scroll: header state, progress, and a few depth layers ----------
  // Text never moves. The shifts are clamped, and they are off below 768px
  // and under reduced motion.

  function clearDepth() {
    mastheads.forEach(function (masthead) {
      masthead.style.setProperty('--sy', '0px');
    });
    parallaxBands.forEach(function (band) {
      band.style.setProperty('--vy', '0px');
    });
    heroes.forEach(function (hero) {
      hero.style.transform = '';
    });
  }

  function updateScroll() {
    scrollQueued = false;
    var y = window.scrollY;
    var max = root.scrollHeight - window.innerHeight;
    root.classList.toggle('is-scrolled', y > 40);
    root.style.setProperty('--progress', (max > 0 ? Math.min(1, y / max) : 0).toFixed(4));

    var wasVisible = heroVisible;
    heroVisible = mastheads.some(function (masthead) {
      return masthead.offsetParent !== null && masthead.getBoundingClientRect().bottom > 0;
    });
    if (heroVisible && !wasVisible) kick();

    if (reducedMotion.matches || window.innerWidth < 768) {
      clearDepth();
      return;
    }

    mastheads.forEach(function (masthead) {
      masthead.style.setProperty('--sy', Math.min(y, 900) + 'px');
    });

    parallaxBands.forEach(function (band) {
      if (band.offsetParent === null) return;
      var rect = band.getBoundingClientRect();
      if (rect.bottom < -300 || rect.top > window.innerHeight + 300) return;
      band.style.setProperty('--vy', (rect.top + rect.height / 2 - window.innerHeight / 2).toFixed(1) + 'px');
    });

    heroes.forEach(function (hero) {
      if (hero.offsetParent === null) return;
      var rect = hero.getBoundingClientRect();
      if (rect.bottom < -40 || rect.top > window.innerHeight + 40) {
        hero.style.transform = '';
        return;
      }
      var shift = Math.max(0, Math.min(24, -rect.top * 0.04));
      hero.style.transform = 'translate3d(0,' + shift.toFixed(2) + 'px,0)';
    });
  }

  function queueScroll() {
    if (scrollQueued) return;
    scrollQueued = true;
    window.requestAnimationFrame(updateScroll);
  }

  function onMotionPreference() {
    if (reducedMotion.matches) {
      disableReveals();
      clearDepth();
      drawChart(0);
    } else {
      enableReveals();
      kick();
    }
    queueScroll();
  }

  if (reducedMotion.addEventListener) {
    reducedMotion.addEventListener('change', onMotionPreference);
  } else if (reducedMotion.addListener) {
    reducedMotion.addListener(onMotionPreference);
  }

  window.addEventListener('scroll', queueScroll, { passive: true });
  window.addEventListener('resize', queueScroll, { passive: true });

  blocks.forEach(function (block) {
    var lang = block.getAttribute('data-lang');
    var buttons = block.querySelectorAll('[data-lang-toggle]');
    Array.prototype.forEach.call(buttons, function (button) {
      button.addEventListener('click', function () {
        apply(lang === 'ar' ? 'en' : 'ar', true);
      });
    });
  });

  // The product lives on its own origin; the page itself never calls the network.
  Array.prototype.forEach.call(document.querySelectorAll('[data-product-link]'), function (link) {
    var path = link.getAttribute('href') || '';
    if (path.charAt(0) === '/') {
      link.setAttribute('href', PRODUCT_URL + path);
    }
  });

  seedSeries();
  enableReveals();
  apply(readSaved() || 'ar', false);
  updateScroll();
})();
