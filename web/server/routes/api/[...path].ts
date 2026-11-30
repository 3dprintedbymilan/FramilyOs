import { getRequestIP, getRequestProtocol, proxyRequest } from 'h3'

export default defineEventHandler((event) => {
  const config = useRuntimeConfig(event)
  const target = `${String(config.apiTarget).replace(/\/$/, '')}${event.path}`
  const ip = getRequestIP(event, { xForwardedFor: true })
  const protocol = getRequestProtocol(event, { xForwardedProto: true })
  return proxyRequest(event, target, {
    headers: {
      'x-forwarded-for': ip ?? '',
      'x-forwarded-proto': protocol,
    },
  })
})
