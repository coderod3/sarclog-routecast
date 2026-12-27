import { createRoot } from 'react-dom/client'
import { App } from './App'
import './styles/base.css'
import './styles/shell.css'
import './styles/screens.css'
import './styles/analysis.css'
import './styles/connections.css'

createRoot(document.getElementById('root')!).render(<App />)
