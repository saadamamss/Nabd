/* Nabd landing page — language choice, document direction, and the one product URL.
   No external requests, no dependencies, no build step. */
(function () {
  'use strict';

  // The only coupling to the product: point this at the app's origin.
  var PRODUCT_URL = 'http://localhost:4200';
  var STORE_KEY = 'nabd-landing-lang';
  var blocks = Array.prototype.slice.call(document.querySelectorAll('[data-lang]'));
  var description = document.querySelector('meta[name="description"]');
  var root = document.documentElement;
  var reducedMotion = window.matchMedia('(prefers-reduced-motion: reduce)');
  var reveals = Array.prototype.slice.call(document.querySelectorAll('[data-reveal]'));
  var heroes = Array.prototype.slice.call(document.querySelectorAll('.hero-visual'));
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
  }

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
      hero.style.removeProperty('--hero-shift');
    });
  }

  // One decorative layer moves a little as the hero passes. Text never moves,
  // the shift is clamped, and it is off below 768px and under reduced motion.
  function updateScroll() {
    scrollQueued = false;
    var scrollY = window.scrollY;
    root.classList.toggle('is-scrolled', scrollY > 40);

    // A thin accent on the header and a soft ambient layer in the masthead
    // answer the scroll; neither belongs to the reading line.
    var range = document.documentElement.scrollHeight - window.innerHeight;
    var progress = range > 0 ? Math.min(1, Math.max(0, scrollY / range)) : 0;
    root.style.setProperty('--scroll-progress', progress.toFixed(4));
    root.style.setProperty('--ambient-shift', Math.min(70, scrollY * 0.06).toFixed(1) + 'px');

    if (reducedMotion.matches || window.innerWidth < 768) {
      root.style.setProperty('--ambient-shift', '0px');
      heroes.forEach(function (hero) {
        hero.style.removeProperty('--hero-shift');
      });
      return;
    }

    heroes.forEach(function (hero) {
      if (hero.offsetParent === null) {
        hero.style.removeProperty('--hero-shift');
        return;
      }
      var rect = hero.getBoundingClientRect();
      if (rect.bottom < -60 || rect.top > window.innerHeight + 60) {
        hero.style.removeProperty('--hero-shift');
        return;
      }
      var shift = Math.max(0, Math.min(48, -rect.top * 0.06));
      hero.style.setProperty('--hero-shift', shift.toFixed(2) + 'px');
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
    } else {
      enableReveals();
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

  enableReveals();
  apply(readSaved() || 'ar', false);
  updateScroll();
})();
