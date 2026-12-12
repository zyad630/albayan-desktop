# WhatsApp Secure Middleware

This is a simple Node.js server that handles WhatsApp messages safely.
It is "Dockerized" so you can host it anywhere (Render, Railway, Fly.io, etc.).

## 🚀 How to Deploy (Easiest Method: Render.com)

1.  **Create a GitHub Repo**: Upload this folder to GitHub.
2.  **Go to Render.com**: Create a Free/Starter account.
3.  **New Web Service**: Connect your GitHub repo.
4.  **Environment Variables**: Add these key-values in the Render Dashboard:
    *   `WHATSAPP_TOKEN`: (Your long Meta token)
    *   `PHONE_NUMBER_ID`: (Your Phone ID)
    *   `CLIENT_API_KEY`: (Choose a password, e.g., `MySecurePass2025`)
5.  **Deploy**: Render will automatically detect the `Dockerfile` and build it.

## 🔗 How to Connect Desktop App

1.  Open your Desktop App.
2.  Go to Settings -> WhatsApp.
3.  **Middleware URL**: Paste the URL Render gives you (e.g., `https://my-whatsapp-app.onrender.com`).
4.  **Middleware API Key**: Enter the `CLIENT_API_KEY` you chose above.
5.  Test!

## 🐳 Docker (Optional / Advanced)

If you want to run it on your own VPS later:

```bash
# Build
docker build -t whatsapp-middleware .

# Run
docker run -d -p 3000:3000 \
  -e WHATSAPP_TOKEN="your_token" \
  -e PHONE_NUMBER_ID="your_id" \
  -e CLIENT_API_KEY="secret" \
  whatsapp-middleware
```
