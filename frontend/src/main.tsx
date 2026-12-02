import { createRoot } from 'react-dom/client';
import './i18n';
import { startApp } from './app/bootstrap';

const container = document.getElementById('root');
if (container === null) {
  throw new Error('The #root element is missing from index.html.');
}

void startApp(createRoot(container));
