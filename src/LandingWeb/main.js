/* Nabd landing page — language choice, document direction, and the one product URL.
   No external requests, no dependencies, no build step. */
(function () {
  'use strict';

  // The only coupling to the product: point this at the app's origin.
  var PRODUCT_URL = 'http://localhost:4200';
  var STORE_KEY = 'nabd-landing-lang';
  var blocks = Array.prototype.slice.call(document.querySelectorAll('[data-lang]'));
  var description = document.querySelector('meta[name="description"]');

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

    save(chosen);
    document.documentElement.setAttribute('data-ready', '');
  }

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

  apply(readSaved() || 'ar', false);
})();
