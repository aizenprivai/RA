#pragma once

// RA-X-2 GGUF Vocabulary Tokenizer (SentencePiece ▁ + GPT-2/BPE Ġ + Byte Fallback)

#include <algorithm>
#include <cstdint>
#include <cstdio>
#include <string>
#include <unordered_map>
#include <vector>

namespace rax {

class RaxTokenizer {
public:
    std::vector<std::string> vocab;
    std::vector<float> scores;
    std::unordered_map<std::string, int32_t> tokenToId;
    int32_t bosId = 1;
    int32_t eosId = 2;
    bool usesSpmSpace = false; // U+2581 (▁)
    bool usesBpeSpace = false; // U+0120 (Ġ)

    void Init(const std::vector<std::string>& tokens, const std::vector<float>& tokScores, int32_t bos, int32_t eos) {
        vocab = tokens;
        scores = tokScores;
        bosId = bos;
        eosId = eos;
        tokenToId.clear();
        tokenToId.reserve(vocab.size() * 2 + 16);
        usesSpmSpace = false;
        usesBpeSpace = false;

        for (size_t i = 0; i < vocab.size(); ++i) {
            tokenToId[vocab[i]] = static_cast<int32_t>(i);
            if (!usesSpmSpace && vocab[i].find("\xE2\x96\x81") != std::string::npos) usesSpmSpace = true;
            if (!usesBpeSpace && vocab[i].find("\xC4\xA0") != std::string::npos) usesBpeSpace = true;
        }
    }

    std::vector<int32_t> Encode(const std::string& text, bool addBos) const {
        std::vector<int32_t> ids;
        if (addBos && bosId >= 0 && static_cast<size_t>(bosId) < vocab.size()) {
            ids.push_back(bosId);
        }
        if (text.empty() || vocab.empty()) return ids;

        std::string normalized;
        normalized.reserve(text.size() * 2);
        if (usesSpmSpace) {
            normalized += "\xE2\x96\x81";
            for (char c : text) {
                if (c == ' ') normalized += "\xE2\x96\x81";
                else normalized.push_back(c);
            }
        } else if (usesBpeSpace) {
            for (char c : text) {
                if (c == ' ') normalized += "\xC4\xA0";
                else normalized.push_back(c);
            }
        } else {
            normalized = text;
        }

        // Greedy longest-match over vocabulary + byte-fallback (<0xXX>)
        size_t pos = 0;
        while (pos < normalized.size()) {
            int32_t bestId = -1;
            size_t bestLen = 0;
            size_t maxTry = std::min<size_t>(32, normalized.size() - pos);
            for (size_t len = maxTry; len >= 1; --len) {
                auto it = tokenToId.find(normalized.substr(pos, len));
                if (it != tokenToId.end()) {
                    bestId = it->second;
                    bestLen = len;
                    break;
                }
            }
            if (bestId >= 0) {
                ids.push_back(bestId);
                pos += bestLen;
            } else {
                unsigned char b = static_cast<unsigned char>(normalized[pos]);
                char hexTok[16];
                std::snprintf(hexTok, sizeof(hexTok), "<0x%02X>", b);
                auto it = tokenToId.find(hexTok);
                if (it != tokenToId.end()) {
                    ids.push_back(it->second);
                } else {
                    ids.push_back(0);
                }
                pos += 1;
            }
        }
        return ids;
    }

    std::string DecodePiece(int32_t id) const {
        if (id < 0 || static_cast<size_t>(id) >= vocab.size()) return std::string();
        const std::string& raw = vocab[static_cast<size_t>(id)];

        // Byte fallback token <0xXX>
        if (raw.size() == 6 && raw[0] == '<' && raw[1] == '0' && raw[2] == 'x' && raw[5] == '>') {
            auto hexVal = [](char ch) -> int {
                if (ch >= '0' && ch <= '9') return ch - '0';
                if (ch >= 'A' && ch <= 'F') return 10 + (ch - 'A');
                if (ch >= 'a' && ch <= 'f') return 10 + (ch - 'a');
                return -1;
            };
            int hi = hexVal(raw[3]);
            int lo = hexVal(raw[4]);
            if (hi >= 0 && lo >= 0) {
                return std::string(1, static_cast<char>((hi << 4) | lo));
            }
        }

        std::string out;
        out.reserve(raw.size());
        for (size_t i = 0; i < raw.size(); ) {
            if (i + 2 < raw.size() &&
                static_cast<unsigned char>(raw[i]) == 0xE2 &&
                static_cast<unsigned char>(raw[i + 1]) == 0x96 &&
                static_cast<unsigned char>(raw[i + 2]) == 0x81) {
                out.push_back(' ');
                i += 3;
            } else if (i + 1 < raw.size() &&
                       static_cast<unsigned char>(raw[i]) == 0xC4 &&
                       static_cast<unsigned char>(raw[i + 1]) == 0xA0) {
                out.push_back(' ');
                i += 2;
            } else if (i + 1 < raw.size() &&
                       static_cast<unsigned char>(raw[i]) == 0xC4 &&
                       static_cast<unsigned char>(raw[i + 1]) == 0x8A) {
                out.push_back('\n');
                i += 2;
            } else {
                out.push_back(raw[i]);
                i += 1;
            }
        }
        return out;
    }
};

} // namespace rax
