ARG BASE=node@sha256:152aceace5c03e2597988763165ee33e3fd3633636db0fc983cd2e126b02cfde
FROM ${BASE}
WORKDIR /app
COPY app.mjs vue.LICENSE ./
COPY public/ ./public/
USER 1000:1000
EXPOSE 8080
HEALTHCHECK --interval=15s --timeout=4s --start-period=5s --retries=3 CMD ["node","app.mjs","--health"]
ENTRYPOINT ["node","app.mjs"]
