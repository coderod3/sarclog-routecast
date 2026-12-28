import { createRoot } from 'react-dom/client'
import { App } from './App'
import './styles/base.css'
import './styles/shell.css'
import './styles/screens.css'
import './styles/analysis.css'
import './styles/connections.css'
import './styles/driver.css'

createRoot(document.getElementById('root')!).render(<App />)
if (import.meta.env.PROD) navigator.serviceWorker?.register(import.meta.env.BASE_URL + 'sw.js').catch(() => {})
