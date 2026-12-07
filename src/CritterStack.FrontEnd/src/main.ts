import { createApp } from 'vue'
import { createPinia } from 'pinia'
import ElementPlus from 'element-plus'

import App from './App.vue'
import router from './router'

import 'element-plus/dist/index.css'
// Element Plus's dark variables, keyed on html.dark (critterstack#73); variables.css, loaded after both, sets critterstack's own colours
// for each theme and wins over Element's where they meet.
import 'element-plus/theme-chalk/dark/css-vars.css'
import './styles/variables.css'

const app = createApp(App)

app.use(createPinia())
app.use(router)
app.use(ElementPlus)

app.mount('#app')
