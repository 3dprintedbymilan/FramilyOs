interface BrowserPlugin {
  open: (options: { url: string }) => Promise<void>
}

export default defineNuxtPlugin(() => {
  if (!isNativeApp(navigator.userAgent)) {
    return
  }

  document.documentElement.classList.add('native-app')

  document.addEventListener('click', (event) => {
    if (event.defaultPrevented || !(event.target instanceof Element)) {
      return
    }
    const anchor = event.target.closest('a[href]')
    const url = externalHttpUrl(anchor?.getAttribute('href'), window.location.origin)
    const browser = (window as unknown as { Capacitor?: { Plugins?: { Browser?: BrowserPlugin } } }).Capacitor?.Plugins?.Browser
    if (!url || !browser) {
      return
    }
    event.preventDefault()
    void browser.open({ url })
  })
})
