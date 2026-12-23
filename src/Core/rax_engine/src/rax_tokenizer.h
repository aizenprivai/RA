#pragma once

// RA-X-2.2 GGUF Vocabulary Tokenizer:
//   - GPT-2 / Qwen2 byte-level BPE with true `tokenizer.ggml.merges` ranks
//   - Special tokens (`<|im_start|>`, `<|im_end|>`, ...) emitted directly
//   - SentencePiece ▁ / GPT-2 Ġ greedy fallback + byte fallback (<0xXX>)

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
    std::unordered_map<std::string, int32_t> mergeRank;
    std::vector<std::string> specialTokens;
    std::vector<uint8_t> specialFlags;
    uint32_t byteToCp[256]{};
    int32_t cpToByte[512]{};
    int32_t bosId = 1;
    int32_t eosId = 2;
    bool usesSpmSpace = false; // U+2581 (▁)
    bool usesBpeSpace = false; // U+0120 (Ġ)
    bool useByteBpe = false;
    bool addBosByDefault = true;

    static bool IsVisibleByte(uint32_t b) {
        return (b >= 33u && b <= 126u) || (b >= 161u && b <= 172u) || (b >= 174u && b <= 255u);
    }

    static void AppendUtf8(std::string& out, uint32_t cp) {
        if (cp < 0x80u) {
            out.push_back(static_cast<char>(cp));
        } else if (cp < 0x800u) {
            out.push_back(static_cast<char>(0xC0u | (cp >> 6u)));
            out.push_back(static_cast<char>(0x80u | (cp & 0x3Fu)));
        } else if (cp < 0x10000u) {
            out.push_back(static_cast<char>(0xE0u | (cp >> 12u)));
            out.push_back(static_cast<char>(0x80u | ((cp >> 6u) & 0x3Fu)));
            out.push_back(static_cast<char>(0x80u | (cp & 0x3Fu)));
        } else {
            out.push_back(static_cast<char>(0xF0u | (cp >> 18u)));
            out.push_back(static_cast<char>(0x80u | ((cp >> 12u) & 0x3Fu)));
            out.push_back(static_cast<char>(0x80u | ((cp >> 6u) & 0x3Fu)));
            out.push_back(static_cast<char>(0x80u | (cp & 0x3Fu)));
        }
    }

    static uint32_t DecodeUtf8At(const std::string& s, size_t& i) {
        unsigned char c = static_cast<unsigned char>(s[i]);
        if (c < 0x80u) {
            i += 1;
            return c;
        }
        if ((c & 0xE0u) == 0xC0u && i + 1 < s.size()) {
            uint32_t cp = ((c & 0x1Fu) << 6u) | (static_cast<unsigned char>(s[i + 1]) & 0x3Fu);
            i += 2;
            return cp;
        }
        if ((c & 0xF0u) == 0xE0u && i + 2 < s.size()) {
            uint32_t cp = ((c & 0x0Fu) << 12u) |
                          ((static_cast<unsigned char>(s[i + 1]) & 0x3Fu) << 6u) |
                          (static_cast<unsigned char>(s[i + 2]) & 0x3Fu);
            i += 3;
            return cp;
        }
        if ((c & 0xF8u) == 0xF0u && i + 3 < s.size()) {
            uint32_t cp = ((c & 0x07u) << 18u) |
                          ((static_cast<unsigned char>(s[i + 1]) & 0x3Fu) << 12u) |
                          ((static_cast<unsigned char>(s[i + 2]) & 0x3Fu) << 6u) |
                          (static_cast<unsigned char>(s[i + 3]) & 0x3Fu);
            i += 4;
            return cp;
        }
        i += 1;
        return c;
    }

    void Init(
        const std::vector<std::string>& tokens,
        const std::vector<float>& tokScores,
        int32_t bos,
        int32_t eos,
        const std::vector<std::string>& merges = {},
        bool addBos = true,
        const std::vector<int32_t>& tokTypes = {}) {
        vocab = tokens;
        scores = tokScores;
        bosId = bos;
        eosId = eos;
        addBosByDefault = addBos;
        tokenToId.clear();
        tokenToId.reserve(vocab.size() * 2 + 16);
        mergeRank.clear();
        specialTokens.clear();
        specialFlags.assign(vocab.size(), 0);
        usesSpmSpace = false;
        usesBpeSpace = false;

        for (size_t i = 0; i < vocab.size(); ++i) {
            tokenToId[vocab[i]] = static_cast<int32_t>(i);
            if (!usesSpmSpace && vocab[i].find("\xE2\x96\x81") != std::string::npos) usesSpmSpace = true;
            if (!usesBpeSpace && vocab[i].find("\xC4\xA0") != std::string::npos) usesBpeSpace = true;
        }

        for (size_t i = 0; i < 256; ++i) {
            uint32_t b = static_cast<uint32_t>(i);
            if (IsVisibleByte(b)) {
                byteToCp[i] = b;
            } else {
                uint32_t n = 0;
                for (uint32_t j = 0; j < 256u; ++j) {
                    if (!IsVisibleByte(j)) {
                        if (j == b) break;
                        n++;
                    }
                }
                byteToCp[i] = 256u + n;
            }
        }
        for (int32_t i = 0; i < 512; ++i) cpToByte[i] = -1;
        for (size_t i = 0; i < 256; ++i) {
            if (byteToCp[i] < 512u) cpToByte[byteToCp[i]] = static_cast<int32_t>(i);
        }

        for (size_t i = 0; i < merges.size(); ++i) {
            size_t sp = merges[i].find(' ');
            if (sp == std::string::npos) continue;
            std::string left = merges[i].substr(0, sp);
            std::string right = merges[i].substr(sp + 1);
            mergeRank[left + "\x1F" + right] = static_cast<int32_t>(i);
        }
        useByteBpe = !mergeRank.empty() && !usesSpmSpace;

        for (size_t i = 0; i < vocab.size(); ++i) {
            const std::string& t = vocab[i];
            bool special = false;
            if (i < tokTypes.size() && (tokTypes[i] == 3 || tokTypes[i] == 4)) special = true;
            if (t.size() >= 4 && t[0] == '<' && t[1] == '|' && t[t.size() - 2] == '|' && t[t.size() - 1] == '>') special = true;
            if (special) {
                specialFlags[i] = 1;
                specialTokens.push_back(t);
            }
        }
        std::sort(specialTokens.begin(), specialTokens.end(), [](const std::string& a, const std::string& b) {
            return a.size() > b.size();
        });
        specialTokens.erase(std::unique(specialTokens.begin(), specialTokens.end()), specialTokens.end());
    }

    bool HasToken(const std::string& token) const {
        return tokenToId.find(token) != tokenToId.end();
    }

    int32_t TokenId(const std::string& token) const {
        auto it = tokenToId.find(token);
        return it == tokenToId.end() ? -1 : it->second;
    }

    int32_t MatchSpecial(const std::string& text, size_t pos, size_t& outLen) const {
        if (text[pos] != '<') return -1;
        for (const std::string& sp : specialTokens) {
            if (sp.size() <= text.size() - pos && text.compare(pos, sp.size(), sp) == 0) {
                outLen = sp.size();
                auto it = tokenToId.find(sp);
                return it == tokenToId.end() ? -1 : it->second;
            }
        }
        return -1;
    }

    void EncodeBpeChunk(const std::string& chunk, std::vector<int32_t>& ids) const {
        if (chunk.empty()) return;
        std::vector<std::string> syms;
        syms.reserve(chunk.size());
        for (unsigned char b : chunk) {
            std::string sym;
            AppendUtf8(sym, byteToCp[b]);
            syms.push_back(std::move(sym));
        }
        while (syms.size() > 1) {
            int32_t bestRank = 0x7FFFFFFF;
            std::string bestLeft, bestRight;
            for (size_t i = 0; i + 1 < syms.size(); ++i) {
                auto it = mergeRank.find(syms[i] + "\x1F" + syms[i + 1]);
                if (it != mergeRank.end() && it->second < bestRank) {
                    bestRank = it->second;
                    bestLeft = syms[i];
                    bestRight = syms[i + 1];
                }
            }
            if (bestRank == 0x7FFFFFFF) break;
            std::vector<std::string> merged;
            merged.reserve(syms.size());
            for (size_t i = 0; i < syms.size(); ) {
                if (i + 1 < syms.size() && syms[i] == bestLeft && syms[i + 1] == bestRight) {
                    merged.push_back(bestLeft + bestRight);
                    i += 2;
                } else {
                    merged.push_back(syms[i]);
                    i += 1;
                }
            }
            syms.swap(merged);
        }
        for (const std::string& sym : syms) {
            auto it = tokenToId.find(sym);
            if (it != tokenToId.end()) {
                ids.push_back(it->second);
                continue;
            }
            // Byte fallback for unknown merged symbols
            size_t p = 0;
            while (p < sym.size()) {
                size_t prev = p;
                uint32_t cp = DecodeUtf8At(sym, p);
                std::string decoded;
                if (cp < 512u && cpToByte[cp] >= 0) {
                    unsigned char b = static_cast<unsigned char>(cpToByte[cp]);
                    char hexTok[16];
                    std::snprintf(hexTok, sizeof(hexTok), "<0x%02X>", b);
                    auto fi = tokenToId.find(hexTok);
                    ids.push_back(fi != tokenToId.end() ? fi->second : 0);
                } else if (cp < 128u) {
                    char hexTok[16];
                    std::snprintf(hexTok, sizeof(hexTok), "<0x%02X>", static_cast<unsigned>(cp & 0xFFu));
                    auto fi = tokenToId.find(hexTok);
                    ids.push_back(fi != tokenToId.end() ? fi->second : 0);
                } else {
                    ids.push_back(0);
                }
                if (p == prev) p++;
            }
        }
    }

    void EncodeByteBpe(const std::string& text, std::vector<int32_t>& ids) const {
        size_t pos = 0;
        while (pos < text.size()) {
            size_t spLen = 0;
            int32_t spId = MatchSpecial(text, pos, spLen);
            if (spId >= 0) {
                ids.push_back(spId);
                pos += spLen;
                continue;
            }
            size_t next = text.size();
            for (size_t p = pos + 1; p < text.size(); ++p) {
                if (text[p] == '<' && MatchSpecial(text, p, spLen) >= 0) {
                    next = p;
                    break;
                }
            }
            EncodeBpeChunk(text.substr(pos, next - pos), ids);
            pos = next;
        }
    }

    std::vector<int32_t> Encode(const std::string& text, bool addBos) const {
        std::vector<int32_t> ids;
        if (addBos && bosId >= 0 && static_cast<size_t>(bosId) < vocab.size()) {
            ids.push_back(bosId);
        }
        if (text.empty() || vocab.empty()) return ids;

        if (useByteBpe) {
            EncodeByteBpe(text, ids);
            return ids;
        }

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

        if (useByteBpe) {
            if (static_cast<size_t>(id) < specialFlags.size() && specialFlags[static_cast<size_t>(id)]) return raw;
            std::string out;
            out.reserve(raw.size());
            size_t i = 0;
            while (i < raw.size()) {
                uint32_t cp = DecodeUtf8At(raw, i);
                if (cp < 512u && cpToByte[cp] >= 0) {
                    out.push_back(static_cast<char>(cpToByte[cp]));
                } else {
                    AppendUtf8(out, cp);
                }
            }
            return out;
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
