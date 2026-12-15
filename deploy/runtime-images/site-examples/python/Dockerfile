ARG BASE=python@sha256:1475c4f5b6bcb7d35e57661d6f5d7429ec4041275633c15f2b49350ac898276d
FROM ${BASE}
WORKDIR /app
COPY app.py ./
COPY public/ ./public/
USER 1000:1000
EXPOSE 8080
HEALTHCHECK --interval=15s --timeout=4s --start-period=5s --retries=3 CMD ["python","-I","-B","app.py","--health"]
ENTRYPOINT ["python","-I","-B","app.py"]
