/* Independently authored numerical reference for the declared PortableSmafFm1
 * model. Input is raw MA-2 voice bytes and the independent Python command ledger.
 * No Yamaha implementation, ROM table, game code, or third-party DSP is linked.
 * This is a data-oriented reference, not the production parser/scheduler.
 */
#include <stdint.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <math.h>
#include <assert.h>

#define ENV ((int64_t)1<<30)
#define GAIN ((int64_t)1<<20)
#define RATIO ((int64_t)1<<24)
#define RATE 48000
static const int attack[16]={16384,11585,8192,5793,4096,2896,2048,1448,1024,724,512,362,256,181,128,91};
static const int decay[16]={0,131072,92682,65536,46341,32768,23170,16384,11585,8192,5793,4096,2896,2048,1448,1024};
static const int release[16]={262144,185364,131072,92682,65536,46341,32768,23170,16384,11585,8192,5793,4096,2896,2048,1448};
static int16_t wave[8][4096];
static int32_t gain[512], cents[129];
static uint32_t notes[128];
static unsigned char patches[16][18];
static uint64_t work;

typedef struct { uint32_t time,kind,channel,value,key,voice; } Event;
typedef struct {
    unsigned char raw[5];
    uint32_t phase,base;
    int state,atten;
    int64_t level,delta[4],target;
} Osc;
typedef struct {
    Osc op[2];
    uint32_t lfo,lfo_delta;
    int history[2],feedback,initialized,counter;
    int volume,expression,pan,modulation;
} Channel;

static int64_t rounded(double x) { return x<0 ? -(int64_t)floor(-x+0.5) : (int64_t)floor(x+0.5); }
static void tables(void) {
    int i;
    const double pi=3.14159265358979323846264338327950288;
    for(i=0;i<4096;i++) wave[0][i]=(int16_t)rounded(32767*sin(2*pi*i/4096));
    for(i=0;i<4096;i++) {
        int s=wave[0][i],d=wave[0][(2*i)%4096];
        wave[1][i]=(int16_t)(s<0?0:s); wave[2][i]=(int16_t)abs(s);
        wave[3][i]=(int16_t)(i%2048<1024?abs(s):0);
        wave[4][i]=(int16_t)(i<2048?d:0); wave[5][i]=(int16_t)(i<2048?abs(d):0);
        wave[6][i]=(int16_t)(i<2048?32767:-32767);
        wave[7][i]=(int16_t)((i<2048?1:-1)*rounded(32767*pow(2,-8.0*(i%2048)/2048)));
    }
    for(i=0;i<512;i++) gain[i]=(int32_t)rounded(GAIN*pow(10,-i/80.0));
    for(i=-64;i<=64;i++) cents[i+64]=(int32_t)rounded(RATIO*pow(2,i/1200.0));
    for(i=0;i<128;i++) notes[i]=(uint32_t)rounded(440*pow(2,(i-69)/12.0)*4294967296.0/RATE);
    assert(wave[0][0]==0 && wave[0][1024]==32767 && wave[0][2048]==0 && wave[0][3072]==-32767);
    assert(gain[0]==GAIN && cents[64]==RATIO);
}
static void write_tables(const char *name) {
    FILE *f=fopen(name,"wb"); assert(f);
    assert(fwrite(wave,sizeof(wave),1,f)==1); assert(fwrite(gain,sizeof(gain),1,f)==1);
    assert(fwrite(cents,sizeof(cents),1,f)==1); assert(fwrite(attack,sizeof(attack),1,f)==1);
    assert(fwrite(decay,sizeof(decay),1,f)==1); assert(fwrite(release,sizeof(release),1,f)==1);
    assert(fwrite(notes,sizeof(notes),1,f)==1); assert(fclose(f)==0);
}
static uint32_t frequency(uint32_t key) {
    if(!(key&0x80000000u)) { assert(key<128); return notes[key]; }
    assert(!(key&0x7fffe000u));
    { uint32_t fnum=(key&1023)*0x10911u>>16,block=(key>>10)&7;
      while(fnum>1023){fnum>>=1;if(block<7)block++;}
      return fnum*(1u<<block)*4096u; }
}
static void pitch(Osc *o,uint32_t step) {
    int octave=0,shift=0,rate[4],i;
    uint64_t comparable=step;
    int a=o->raw[0],b=o->raw[1],c=o->raw[2],d=o->raw[3];
    o->base=step;
    while(comparable>=(uint64_t)notes[60]*2 && octave<8) { comparable/=2; octave++; }
    while(comparable<notes[60] && octave>-8) { comparable*=2; octave--; }
    if(a&1) { shift=octave/2; if(shift>2)shift=2; if(shift<-2)shift=-2; }
    rate[0]=attack[c>>4]; rate[1]=decay[b&15];
    rate[2]=(a&4) || !(b>>4) ? 0:release[b>>4];
    rate[3]=release[(a&2)?4:b>>4];
    for(i=0;i<4;i++) {
        int n=rate[i];
        if(!n)o->delta[i]=0;
        else {
            n=shift<0?n<<-shift:n>>shift; if(n<1)n=1;
            o->delta[i]=(ENV+n-1)/n;
        }
    }
    o->target=ENV*gain[(c&15)*12]/GAIN;
    i=(d&3)==0?0:(d&3)==1?6:(d&3)==2?12:24;
    i=3*(d>>2)+(octave>0?octave:0)*i; if(i>511)i=511;
    o->atten=gain[i];
}
static int oscillator(Osc *o,int64_t modulation,int lfo,int channel_modulation) {
    int a=o->raw[0],e=o->raw[4],vib,c,ix;
    int64_t increment,value;
    if(o->state==0) { o->level+=o->delta[0]; if(o->level>=ENV) {o->level=ENV;o->state=1;} }
    else if(o->state==1 && o->delta[1]) { o->level-=o->delta[1]; if(o->level<=o->target) {o->level=o->target;o->state=2;} }
    else if(o->state==2 || o->state==3) { o->level-=o->delta[o->state]; if(o->level<=0) {o->level=0;o->state=4;} }
    vib=(a&8)?(2<<(e>>6)):0;
    c=lfo*(vib+channel_modulation)/32767;
    increment=(int64_t)o->base*cents[c+64]/RATIO;
    increment=a>>4?increment*(a>>4):increment/2;
    o->phase+=(uint32_t)increment;
    ix=(o->phase+(uint32_t)modulation)>>20;
    value=(int64_t)wave[e&7][ix]*o->level/ENV*o->atten/GAIN;
    if(e&8) {
        ix=(lfo+32767)*(4<<((e>>4)&3))/65534;
        value=value*gain[ix]/GAIN;
    }
    return (int)value;
}
static void action(Channel channels[16],Event event) {
    Channel *c;
    uint32_t step;
    int i;
    if(event.kind==0)return;
    assert(event.channel<16); c=&channels[event.channel];
    switch(event.kind) {
    case 1:c->volume=(int)event.value;return;
    case 2:c->expression=(int)event.value;return;
    case 3:c->pan=(int)event.value;return;
    case 4:c->modulation=(int)event.value;return;
    case 5:case 6:
        step=frequency(event.key); c->counter=(c->counter+1)&255;
        if(c->counter==1) {
            const unsigned char *p=patches[event.voice];
            assert(event.voice<16 && (p[5]&7)==0 && p[6]==1);
            memset(c->op,0,sizeof(c->op));
            c->feedback=(p[5]>>3)&7;c->lfo=0;
            c->lfo_delta=(uint32_t)(((uint64_t)((p[5]>>6)+1)*2*4294967296u+24000)/RATE);
            c->history[0]=c->history[1]=0;
            for(i=0;i<2;i++) { memcpy(c->op[i].raw,p+7+5*i,5);pitch(&c->op[i],step); }
            c->initialized=1;
        } else { assert(c->initialized); for(i=0;i<2;i++)pitch(&c->op[i],step); }
        return;
    case 7:case 8:
        c->counter=0;
        if(c->initialized)for(i=0;i<2;i++) {
            if(c->op[i].state!=4)c->op[i].state=3;
            if(event.kind==8)pitch(&c->op[i],frequency(event.key));
        }
        return;
    default:assert(0);
    }
}
static int active(const Channel channels[16]) {
    int i;for(i=0;i<16;i++)if(channels[i].initialized&&channels[i].op[1].state!=4)return 1;
    return 0;
}
static void sample(Channel channels[16],int16_t frame[2]) {
    static const int depths[5]={0,4,8,16,24};
    int i;
    int64_t left=0,right=0;
    for(i=0;i<16;i++) {
        Channel *c=&channels[i];
        int lfo,m,y;
        int64_t phase,x;
        if(!c->initialized || c->op[1].state==4)continue;
        work+=2;assert(work<=256000000);
        c->lfo+=c->lfo_delta;lfo=wave[0][c->lfo>>20];
        phase=((int64_t)c->history[0]+c->history[1])*c->feedback*4294967296LL/(2LL*32767*16);
        m=oscillator(&c->op[0],phase,lfo,depths[c->modulation]);
        c->history[1]=c->history[0];c->history[0]=m;
        y=oscillator(&c->op[1],(int64_t)m*2147483648u/32767,lfo,depths[c->modulation]);
        x=(int64_t)y*c->volume*c->expression/(127*127);
        left+=x*(127-c->pan)/127;right+=x*c->pan/127;
    }
    frame[0]=(int16_t)(left/16);frame[1]=(int16_t)(right/16);
}
static uint32_t u32(FILE *file) {
    unsigned char b[4];assert(fread(b,1,4,file)==4);
    return b[0]|(uint32_t)b[1]<<8|(uint32_t)b[2]<<16|(uint32_t)b[3]<<24;
}
int main(int argc,char **argv) {
    FILE *input,*output;
    uint32_t voices,count,end,i,n;
    uint64_t at=0;
    int16_t frame[2];
    Channel channels[16]={0};
    Event *events;
    assert(argc==4 || argc==5);tables();
    if(argc==5)write_tables(argv[4]);
    input=fopen(argv[1],"rb");assert(input);
    assert(u32(input)==0x314d4653);voices=u32(input);count=u32(input);end=u32(input);
    assert(voices>0&&voices<=16&&count<=200000&&end<=RATE*600);
    for(i=0;i<voices;i++)assert(fread(patches[i],1,18,input)==18);
    events=(Event*)calloc(count,sizeof(Event));assert(events);
    for(i=0;i<count;i++) {
        events[i].time=u32(input);events[i].kind=u32(input);events[i].channel=u32(input);
        events[i].value=u32(input);events[i].key=u32(input);events[i].voice=u32(input);
        assert(events[i].time<=end && (i==0||events[i-1].time<=events[i].time));
    }
    assert(fgetc(input)==EOF);fclose(input);
    for(i=0;i<16;i++){channels[i].volume=100;channels[i].expression=127;channels[i].pan=64;}
    output=fopen(argv[2],"wb");assert(output);
    for(n=0;n<count;n++) {
        while(at<events[n].time) {sample(channels,frame);assert(fwrite(frame,2,2,output)==2);at++;}
        action(channels,events[n]);
    }
    while(at<end){sample(channels,frame);assert(fwrite(frame,2,2,output)==2);at++;}
    for(i=0;i<16;i++)if(channels[i].initialized)for(n=0;n<2;n++)
        if(channels[i].op[n].state!=4)channels[i].op[n].state=3;
    while(active(channels)) {
        assert(at-end<RATE*120);
        sample(channels,frame);assert(fwrite(frame,2,2,output)==2);at++;
    }
    assert(fclose(output)==0);free(events);
    output=fopen(argv[3],"w");assert(output);
    fprintf(output,"{\"frames\":%llu,\"sourceFrames\":%u,\"releaseFrames\":%llu,\"operatorSteps\":%llu}\n",
        (unsigned long long)at,end,(unsigned long long)(at-end),(unsigned long long)work);
    assert(fclose(output)==0);return 0;
}
