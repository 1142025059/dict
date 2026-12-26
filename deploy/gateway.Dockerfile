FROM golang:1.24-alpine AS build
WORKDIR /src
COPY go.mod ./
COPY cmd ./cmd
COPY internal ./internal
RUN CGO_ENABLED=0 go build -trimpath -ldflags="-s -w" -o /out/dict ./cmd/dict

FROM alpine:3.20
RUN apk add --no-cache ca-certificates tzdata && addgroup -S dict && adduser -S dict -G dict
WORKDIR /app
COPY --from=build /out/dict /app/dict
COPY config.example.json /app/config.example.json
RUN mkdir -p /app/data/logs && chown -R dict:dict /app
USER dict
EXPOSE 8787
ENTRYPOINT ["/app/dict", "-root", "/app"]
