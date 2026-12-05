FROM node:22-alpine AS build
WORKDIR /app
COPY package*.json ./
RUN npm ci
COPY . .
ARG VITE_KEYCLOAK_AUTHORITY=http://localhost:8280/realms/cleanarchitecture
ARG VITE_ADMIN_API_URL=http://localhost:8087
ARG VITE_OIDC_CLIENT_ID=cleanarchitecture-admin-ui
ENV VITE_KEYCLOAK_AUTHORITY=$VITE_KEYCLOAK_AUTHORITY \
    VITE_ADMIN_API_URL=$VITE_ADMIN_API_URL \
    VITE_OIDC_CLIENT_ID=$VITE_OIDC_CLIENT_ID
RUN npm run build

FROM nginx:1.27-alpine
COPY nginx.conf /etc/nginx/conf.d/default.conf
COPY --from=build /app/dist /usr/share/nginx/html
EXPOSE 8080