// SPDX-License-Identifier: GPL-3.0-or-later
// Decode the player's original menu art and fonts. No extracted art is shipped.
#pragma once
#include <map>
#include <string_view>
#include <cstdlib>

namespace stardew_art {
struct Texture { unsigned w=0,h=0; std::vector<uint8_t> pixels; };
struct Reader {
    std::vector<uint8_t> data; size_t at=0; bool ok=true;
    bool take(size_t n) { if(!ok || at>data.size() || n>data.size()-at){ok=false;return false;}at+=n;return true; }
    uint32_t word() { if(!take(4))return 0;uint32_t v;std::memcpy(&v,data.data()+at-4,4);return v; }
    uint32_t seven() { uint32_t v=0;for(unsigned s=0;s<35;s+=7){if(!take(1))return 0;unsigned c=data[at-1];if(s==28 && (c&0xf0)){ok=false;return 0;}v|=(c&127)<<s;if(!(c&128))return v;}ok=false;return 0; }
    uint32_t utf8() {
        if(!take(1))return 0;unsigned c=data[at-1],n=c<128?0:c>=0xc2&&c<0xe0?1:c<0xf0?2:c<=0xf4?3:4;
        if(n==4 || (c>=128 && c<0xc2)){ok=false;return 0;}
        uint32_t v=c&((1u<<(6-n))-1);if(!n)return c;
        for(unsigned k=0;k<n;k++){if(!take(1))return 0;c=data[at-1];if((c&0xc0)!=0x80){ok=false;return 0;}v=(v<<6)|(c&63);}
        if(v<(n==1?128u:n==2?2048u:65536u) || v>0x10ffff || (v>=0xd800 && v<=0xdfff))ok=false;
        return v;
    }
};
inline bool decompress(const uint8_t *src,size_t n,std::vector<uint8_t>& out) {
    size_t a=0,b=0;
    while(a<n){unsigned token=src[a++];size_t literals=token>>4,match=token&15;
        if(literals==15){unsigned c;do{if(a>=n)return false;c=src[a++];literals+=c;}while(c==255);}
        if(literals>n-a || literals>out.size()-b)return false;
        std::memcpy(out.data()+b,src+a,literals);a+=literals;b+=literals;
        if(a==n)return b==out.size();if(n-a<2)return false;
        unsigned delta=src[a]|(unsigned(src[a+1])<<8);a+=2;if(!delta || delta>b)return false;
        if(match==15){unsigned c;do{if(a>=n)return false;c=src[a++];match+=c;}while(c==255);}
        match+=4;if(match>out.size()-b)return false;for(size_t k=0;k<match;k++){out[b]=out[b-delta];++b;}
    }return b==out.size();
}
inline bool open(const EdenDsmodHostApi *h,const char *path,Reader& r,std::string *first=nullptr) {
    size_t size=h->read_romfs(h->userdata,path,0,nullptr,0);
    if(size<14 || size>32u*1024*1024)return false;
    std::vector<uint8_t> src(size);if(h->read_romfs(h->userdata,path,0,src.data(),size)!=size || std::memcmp(src.data(),"XNB",3))return false;
    auto u32=[](const uint8_t *p){uint32_t v;std::memcpy(&v,p,4);return v;};
    if(u32(src.data()+6)!=size || src[5]&0x80)return false;
    if(src[5]&0x40){unsigned n=u32(src.data()+10);if(n>32u*1024*1024)return false;r.data.resize(n);if(!decompress(src.data()+14,size-14,r.data))return false;}
    else r.data.assign(src.begin()+10,src.end());
    unsigned n=r.seven();if(!n || n>16)return false;
    for(unsigned i=0;i<n;i++){unsigned bytes=r.seven();size_t at=r.at;if(bytes>2048 || !r.take(bytes+4))return false;if(!i && first)first->assign((const char*)r.data.data()+at,bytes);}
    unsigned shared=r.seven(),type=r.seven();return r.ok && !shared && type==1;
}
inline bool stringTable(const EdenDsmodHostApi* h,const std::string& path,std::map<std::string,std::string>& table){
    Reader r;std::string type;
    if(!open(h,path.c_str(),r,&type)||type.find("DictionaryReader`2[[System.String")==std::string::npos)return false;
    const auto count=r.word();
    if(count>8192)return false;
    auto field=[&](){
        if(r.seven()!=2){r.ok=false;return std::string{};} // StringReader
        auto size=r.seven();auto start=r.at;
        if(size>8192||!r.take(size)){r.ok=false;return std::string{};}
        return std::string(reinterpret_cast<const char*>(r.data.data()+start),size);
    };
    std::map<std::string,std::string> result;
    for(uint32_t n=0;n<count&&r.ok;n++){auto key=field();auto value=field();result.emplace(std::move(key),std::move(value));}
    if(!r.ok)return false;
    table=std::move(result);
    return true;
}
inline bool texture(Reader& r,Texture& t) {
    unsigned format=r.word();t.w=r.word();t.h=r.word();unsigned mips=r.word(),bytes=r.word();
    if(!r.ok || format || !t.w || !t.h || t.w>4096 || t.h>4096 || !mips || uint64_t(t.w)*t.h*4!=bytes || !r.take(bytes))return false;
    t.pixels.assign(r.data.begin()+r.at-bytes,r.data.begin()+r.at);return true;
}
inline bool texture(const EdenDsmodHostApi *h,const char *file,Texture& t) {
    Reader r;std::string type;return open(h,file,r,&type) && type.find("Texture2DReader")!=std::string::npos && texture(r,t);
}
struct Glyph { int x=0,y=0,w=0,h=0,dx=0,dy=0,advance=0,page=0; };
inline int attribute(std::string_view tag,std::string_view key,int fallback=-1) {
    std::string match=" "+std::string(key)+"=\"";size_t at=tag.find(match);if(at==tag.npos)return fallback;
    at+=match.size();size_t end=tag.find('"',at);if(end==tag.npos || end-at>10)return fallback;
    std::string value(tag.substr(at,end-at));char *stop;long n=std::strtol(value.c_str(),&stop,10);
    return *stop || n<-4096 || n>0x10ffff ? fallback:int(n);
}
struct Font {
    std::map<uint32_t,Glyph> glyphs;std::vector<Texture> pages;
    bool loadChinese(const EdenDsmodHostApi *h) {
        Reader r;std::string type;if(!open(h,"Content/Fonts/Chinese.xnb",r,&type) || type.find("BmFont.XmlSourceReader")==std::string::npos)return false;
        unsigned bytes=r.seven();size_t start=r.at;if(!r.take(bytes))return false;
        std::string_view xml((const char*)r.data.data()+start,bytes);
        size_t at=0;while((at=xml.find("<char ",at))!=xml.npos){size_t end=xml.find('>',at);if(end==xml.npos || end-at>1024)return false;auto tag=xml.substr(at,end-at);at=end+1;
            int id=attribute(tag,"id"),page=attribute(tag,"page");Glyph g{attribute(tag,"x"),attribute(tag,"y"),attribute(tag,"width"),attribute(tag,"height"),attribute(tag,"xoffset"),attribute(tag,"yoffset"),attribute(tag,"xadvance"),page};
            if(id<0 || page<0 || page>3 || g.x<0 || g.y<0 || g.w<0 || g.h<0 || g.advance<0 || g.advance>128)return false;
            glyphs[uint32_t(id)]=g;if(glyphs.size()>65536)return false;
        }
        pages.resize(4);for(unsigned i=0;i<4;i++){std::string file="Content/Fonts/Chinese_"+std::to_string(i)+".xnb";if(!texture(h,file.c_str(),pages[i]))return false;}
        for(auto& [id,g]:glyphs)if(unsigned(g.x+g.w)>pages[g.page].w || unsigned(g.y+g.h)>pages[g.page].h)return false;
        return !glyphs.empty();
    }
    bool loadLatin(const EdenDsmodHostApi *h) {
        Reader r;std::string type;if(!open(h,"Content/Fonts/SmallFont.xnb",r,&type) || type.find("SpriteFontReader")==std::string::npos || r.seven()!=2)return false;
        pages.resize(1);if(!texture(r,pages[0]))return false;
        std::vector<Glyph> entries;for(unsigned list=0;list<2;list++){
            if(r.seven()!=3)return false;unsigned n=r.word();if(!n || n>1024 || (list && n!=entries.size()))return false;if(!list)entries.resize(n);
            for(unsigned i=0;i<n;i++){int x=int(r.word()),y=int(r.word()),w=int(r.word()),height=int(r.word());if(list){entries[i].dx=x;entries[i].dy=y;}else{entries[i].x=x;entries[i].y=y;entries[i].w=w;entries[i].h=height;}}
        }
        if(r.seven()!=5 || r.word()!=entries.size())return false;
        std::vector<uint32_t> chars;for(size_t i=0;i<entries.size();i++)chars.push_back(r.utf8());
        unsigned line=r.word();uint32_t bits=r.word();float spacing;std::memcpy(&spacing,&bits,4);
        if(line!=32 || !std::isfinite(spacing) || std::fabs(spacing)>32 || r.seven()!=7 || r.word()!=entries.size())return false;
        for(unsigned i=0;i<entries.size();i++){float k[3];for(float& f:k){bits=r.word();std::memcpy(&f,&bits,4);if(!std::isfinite(f)||std::fabs(f)>128)return false;}
            auto& g=entries[i];g.dx+=int(k[0]);g.advance=int(k[0]+k[1]+k[2]+spacing);
            if(g.x<0||g.y<0||g.w<0||g.h<0||unsigned(g.x+g.w)>pages[0].w||unsigned(g.y+g.h)>pages[0].h)return false;glyphs[chars[i]]=g;
        }return r.ok;
    }
};
struct TextRenderer {
    Font latin,chinese;bool ready=false;
    bool draw(const EdenDsmodHostApi *h,const char *value,Texture& out,int wrap=0) {
        size_t length=std::strlen(value);
        if(!length||length>(wrap?4096:512)||wrap<0||wrap>2048)return false;
        if(!ready){
            Font a,b;
            if(!a.loadLatin(h)||!b.loadChinese(h))return false;
            latin=std::move(a);chinese=std::move(b);ready=true;
        }
        Reader r;
        r.data.assign(value,value+length);
        std::vector<uint32_t> chars;
        bool cjk=false;
        while(r.at<r.data.size()&&chars.size()<size_t(wrap?1024:96)){
            uint32_t c=r.utf8();
            if(!r.ok)return false;
            if(c==0x2212)c='-';
            chars.push_back(c);
            cjk|=c>255;
        }
        if(r.at!=r.data.size())return false;
        const Font& font=cjk?chinese:latin;
        std::vector<const Glyph*> glyphs;
        glyphs.reserve(chars.size());
        for(uint32_t c:chars){
            auto it=font.glyphs.find(c);
            if(wrap&&c!='\n'&&it==font.glyphs.end())return false;
            glyphs.push_back(it==font.glyphs.end()?nullptr:&it->second);
        }
        struct Line {size_t first,last;};
        std::vector<Line> lines;
        int width=2;
        for(size_t first=0;first<chars.size();){
            size_t last=first,space=first;
            int measured=2,breakWidth=2;
            for(;last<chars.size();last++){
                uint32_t c=chars[last];
                if(wrap&&c=='\n')break;
                int advance=glyphs[last]?glyphs[last]->advance:0;
                if(wrap&&measured+advance>wrap&&last>first){
                    // Prefer a word boundary in Latin runs. CJK can wrap
                    // between glyphs without an intervening space.
                    if(c<128&&space>first){last=space;measured=breakWidth;}
                    break;
                }
                if(c==' '){space=last;breakWidth=measured;}
                measured+=advance;
            }
            lines.push_back({first,last});
            width=std::max(width,measured);
            first=last;
            if(wrap&&first<chars.size()&&(chars[first]==' '||chars[first]=='\n'))first++;
        }
        constexpr int glyphHeight=33,lineHeight=40;
        size_t height=(lines.size()-1)*lineHeight+glyphHeight;
        if(width<=2||width>4096||height>2048||size_t(width)*height>1024*1024)return false;
        out.w=unsigned(width);out.h=unsigned(height);out.pixels.assign(size_t(width)*height*4,0);
        for(size_t row=0;row<lines.size();row++){
            int pen=1;
            for(size_t n=lines[row].first;n<lines[row].last;n++){
                if(!glyphs[n])continue;
                const auto& g=*glyphs[n];
                const auto& tex=font.pages[g.page];
                for(int y=0;y<g.h;y++)for(int x=0;x<g.w;x++){
                    int dx=pen+g.dx+x,dy=g.dy+y;
                    if(dx<0||dx>=width||dy<0||dy>=glyphHeight)continue;
                    unsigned alpha=tex.pixels[(size_t(g.y+y)*tex.w+g.x+x)*4+3];
                    size_t dst=((row*lineHeight+dy)*width+dx)*4;
                    // Premultiplied Game1.textColor (85, 40, 28).
                    out.pixels[dst]=uint8_t(85*alpha/255);
                    out.pixels[dst+1]=uint8_t(40*alpha/255);
                    out.pixels[dst+2]=uint8_t(28*alpha/255);
                    out.pixels[dst+3]=uint8_t(alpha);
                }
                pen+=g.advance;
            }
        }
        return true;
    }
};
}
