# Use a lightweight Node.js image
FROM node:18-alpine

# Set working directory
WORKDIR /app

# Copy package files first (for caching)
COPY package*.json ./

# Install dependencies
RUN npm install --production

# Copy the rest of the app code
COPY . .

# Expose the port (Render/Heroku usually assign a dynamic PORT, handled by env var)
EXPOSE 3000

# Start the application
CMD ["npm", "start"]
