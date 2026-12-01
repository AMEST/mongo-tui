(() => {
  const storageKey = 'mongotui.theme';
  const themes = Object.freeze({ auto: 'auto', light: 'light', dark: 'dark' });
  const jsonContentType = 'application/json';
  const downloadUrlLifetimeMs = 1000;
  const preference = () => { try { return localStorage.getItem(storageKey) || themes.auto; } catch { return themes.auto; } };
  const apply = value => {
    document.documentElement.dataset.theme = value === themes.auto ? (matchMedia('(prefers-color-scheme: dark)').matches ? themes.dark : themes.light) : value;
  };
  window.mongoTuiTheme = {
    set(value) { try { localStorage.setItem(storageKey, value); } catch {} apply(value); },
    toggle() { this.set(document.documentElement.dataset.theme === themes.dark ? themes.light : themes.dark); },
    language(value) { document.documentElement.lang = value; }
  };
  apply(preference());
  matchMedia('(prefers-color-scheme: dark)').addEventListener('change', () => apply(preference()));
  const download = (name, blob) => {
    const url = URL.createObjectURL(blob), link = document.createElement('a');
    link.href = url; link.download = name; link.click();
    setTimeout(() => URL.revokeObjectURL(url), downloadUrlLifetimeMs);
  };
  window.mongoTuiFiles = {
    downloadOutput(ticket) {
      const form = document.createElement('form'), input = document.createElement('input');
      let target = document.getElementById('query-output-download');
      if (!target) {
        target = document.createElement('iframe');
        target.id = target.name = 'query-output-download';
        target.hidden = true;
        document.body.append(target);
      }
      form.target = target.name;
      form.method = 'post';
      form.action = '/query-output';
      input.type = 'hidden';
      input.name = 'ticket';
      input.value = ticket;
      form.append(input);
      document.body.append(form);
      form.submit();
      form.remove();
    },
    downloadText(name, text) { download(name, new Blob([text], {type: jsonContentType})); },
    async downloadStream(name, stream) { download(name, new Blob([await stream.arrayBuffer()], {type: jsonContentType})); },
    copy(text) { return navigator.clipboard.writeText(text); }
  };
  window.mongoTuiOutput = {
    follow(container) {
      let following = true;
      const scrollToEnd = () => { container.scrollTop = container.scrollHeight; };
      container.addEventListener('scroll', () => {
        following = container.scrollHeight - container.clientHeight - container.scrollTop < 4;
      }, { passive: true });
      new MutationObserver(() => { if (following) scrollToEnd(); }).observe(container, {
        childList: true, characterData: true, subtree: true
      });
      scrollToEnd();
    }
  };
})();
