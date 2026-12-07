import { createRoot } from 'react-dom/client';
import { App } from './ui/App';
import { pageLayout } from './screen';
import { chooseLanguage, setLanguage } from './text';
import './styles.css';

// The pages at the scale of the window, or laid out for a phone (screen.ts pageLayout). The frame of the engine is
// not scaled.
function fitPages() {
  const { compact, scale } = pageLayout(window.innerWidth, window.innerHeight);
  document.documentElement.classList.toggle('compact', compact);
  document.documentElement.style.setProperty('--ui-scale', String(scale));
}

fitPages();
window.addEventListener('resize', fitPages);

// Safari zooms a page with two fingers whatever its viewport says: its gestures are stopped, so that the fingers are the
// game's and the lists'. Other browsers keep to the viewport and to touch-action (styles.css).
for (const type of ['gesturestart', 'gesturechange'])
  document.addEventListener(type, (event) => event.preventDefault());

// The language first, so that no page shows in English before it: English if its texts cannot be loaded.
setLanguage(chooseLanguage(), false)
  .catch(() => undefined)
  .finally(() => createRoot(document.getElementById('root')!).render(<App />));
