"""Original-instruction export observations for explicit full timer services."""
from thps3_audio import require, source, stream_records
from thps3_audio_program_observer import metadata, normalize
from thps3_audio_startup_observer import StartupObservedProgramCpu
from thps3_audio_timer import TimerCpu, find_block
from validate_thps3_audio_program_export import integer, requests as old_requests
from validate_audio_events_export import unique_object
import json


def requests(raw):
    require(1 <= len(raw) <= 1024 * 1024, 'Operations input exceeds byte bound')
    root = json.loads(raw, object_pairs_hook=unique_object)
    require(type(root) is dict and set(root) == {'schemaVersion', 'operations'}, 'Unknown operations schema')
    integer(root['schemaVersion'], 1, 1)
    rows = root['operations']
    require(type(rows) is list and 1 <= len(rows) <= 3600, 'Invalid operation count')
    for row in rows:
        if type(row) is not dict or row.get('operation') != 'timer':
            old_requests(json.dumps(dict(schemaVersion=1, operations=[row])).encode())
            continue
        require(set(row) == {'operation', 'hardware', 'bankShadow', 'statReadValues'}, 'Missing or irrelevant timer operands')
        old_requests(json.dumps(dict(schemaVersion=1, operations=[dict(operation='resetQueue', hardware=row['hardware'])])).encode())
        integer(row['bankShadow'], 0, 255)
        reads = row['statReadValues']
        require(type(reads) is list and 2 <= len(reads) <= 256, 'Timer requires 2..256 explicit STAT observations')
        for value in reads:
            integer(value, 0, 255)
    return rows


class TimerExportCpu(TimerCpu):
    def __init__(self, rom, state, bank, ordinal, request):
        super().__init__(rom, state, bank, request['bankShadow'], request['hardware']['nr51'],
                         request['statReadValues'], ordinal)
        self.request = request
        self.before = metadata(state, bank, ordinal)
        self.observed_calls = []
        self.observed_cartridge_writes = []
        # Read the count only after the original mode gate, and resolve an
        # owned block only on the original active path. No translated model.
        self.disposition = 'Disabled'
        self.source_block = None
        if state[114] != 0:
            count = state[103] | state[104] << 8
            self.disposition = 'Exhausted'
            if count != 0:
                require(request['bankShadow'] < 64, 'Unowned active restoration shadow')
                block = find_block(stream_records(rom), state)
                self.source_block = dict(streamIndex=block['streamIndex'], blockIndex=block['blockIndex'],
                                         source=source(rom, block['bank'], block['address'], 16))
                self.disposition = 'Transfer' if count > 1 else 'FinalTransfer'

    def state(self):
        return bytes(self.mem[0xC400:0xC46F] + self.mem[0xC974:0xC99F])

    def operation(self, index):
        raw = self.run()
        writes = [dict(ordinal=row['ordinal'], phase='Timer', codeBank=0, mappedBank=row['mappedBank'],
                       instructionAddress=row['instructionAddress'], register=row['address'], value=row['value'],
                       driverCallIndex=-1) for row in raw['writes']]
        actions = [dict(driverCallIndex=-1, codeBank=0, instructionAddress=row['instructionAddress'],
                        kind='Enable', afterWriteOrdinal=row['afterWriteOrdinal']) for row in raw['interruptActions']]
        stat = [dict(index=row['index'], instructionAddress=row['instructionAddress'], register=0xFF41,
                     value=row['value'], afterWriteOrdinal=row['afterWriteOrdinal']) for row in raw['statReads']]
        request = normalize(self.request)
        request.update(bankShadow=self.request['bankShadow'], statReadValues=self.request['statReadValues'])
        return dict(index=index, input=request, before=self.before, after=metadata(self.state(), self.bank, self.ordinal),
                    hardwareAfter=dict(self.request['hardware'], nr51=raw['nr51']), selection=None, appends=[],
                    writes=writes, cartridgeControlWrites=[], interruptActions=actions, driverCalls=[],
                    timer=dict(disposition=self.disposition, bankShadow=raw['bankShadow'], sourceBlock=self.source_block,
                               statReads=stat, sourceReturn=dict(codeBank=0, instructionAddress=0x0A0C, opcode=0xD9,
                                                                 afterWriteOrdinal=self.ordinal)))


def observer(rom, state, bank, ordinal, request):
    kind = TimerExportCpu if request['operation'] == 'timer' else StartupObservedProgramCpu
    return kind(rom, state, bank, ordinal, request)
