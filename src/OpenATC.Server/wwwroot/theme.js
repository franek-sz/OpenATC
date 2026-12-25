'use strict';

// Loaded in the head, so that the page never flashes in the wrong theme.
// Follows Windows until the pilot picks the other theme, and again once they switch back.
const systemDark = matchMedia('(prefers-color-scheme: dark)');
const systemTheme = () => systemDark.matches ? 'dark' : 'light';

function applyTheme() {
  document.documentElement.dataset.theme = localStorage.getItem('theme') ?? systemTheme();
}

function toggleTheme() {
  const next = document.documentElement.dataset.theme === 'dark' ? 'light' : 'dark';
  if (next === systemTheme()) localStorage.removeItem('theme');
  else localStorage.setItem('theme', next);
  applyTheme();
}

systemDark.addEventListener('change', applyTheme);
applyTheme();
