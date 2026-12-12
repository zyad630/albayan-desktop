require('dotenv').config();
const express = require('express');
const axios = require('axios');
const cors = require('cors');

const app = express();
app.use(express.json());
app.use(cors()); // Allow all origins (or restrict to your specific domains if needed)

const PORT = process.env.PORT || 3000;

// Environment Variables
const WHATSAPP_TOKEN = process.env.WHATSAPP_TOKEN;
const PHONE_NUMBER_ID = process.env.PHONE_NUMBER_ID;
// A secret key you invent to secure your own API (so randos don't use it)
const CLIENT_API_KEY = process.env.CLIENT_API_KEY;

app.get('/', (req, res) => {
    res.send('WhatsApp Service is Running 🚀');
});

// The Main Sending Endpoint
app.post('/api/send', async (req, res) => {
    try {
        // 1. Security Check
        const providedKey = req.headers['x-api-key'];
        if (CLIENT_API_KEY && providedKey !== CLIENT_API_KEY) {
            return res.status(401).json({ success: false, error: 'Unauthorized: Invalid API Key' });
        }

        // 2. Dynamic Credentials (Backwards Compatible)
        // If the App sends specific credentials, use them. Otherwise, use Server Env (Default Branch).
        const token = req.body.token || WHATSAPP_TOKEN;
        const phoneId = req.body.phone_id || PHONE_NUMBER_ID;

        const { phone, template, language, components } = req.body;

        if (!token || !phoneId) {
            return res.status(500).json({ success: false, error: 'Server Configuration Error: No WhatsApp Token configured.' });
        }

        if (!phone || !template) {
            return res.status(400).json({ success: false, error: 'Missing phone or template' });
        }

        // 3. Prepare WhatsApp Graph API Payload
        const url = `https://graph.facebook.com/v17.0/${phoneId}/messages`;

        const payload = {
            messaging_product: "whatsapp",
            to: phone,
            type: "template",
            template: {
                name: template,
                language: { code: language || "ar" },
                components: components || []
            }
        };

        // 4. Send to WhatsApp
        const response = await axios.post(url, payload, {
            headers: {
                'Authorization': `Bearer ${token}`,
                'Content-Type': 'application/json'
            }
        });

        // 4. Return Success
        console.log(`[Success] Sent to ${phone}`);
        return res.json({ success: true, data: response.data });

    } catch (error) {
        // Handle Errors gracefully
        const errorMsg = error.response?.data || error.message;
        console.error(`[Error] Failed to send to ${req.body.phone}:`, JSON.stringify(errorMsg));
        return res.status(500).json({ success: false, error: errorMsg });
    }
});

app.listen(PORT, () => {
    console.log(`Server running on port ${PORT}`);
});
